// SPDX-License-Identifier: GPL-3.0-only
// The part buffers as CDXMeshVB holds them (onslaught-decomp src/DXMeshVB.cpp and DXMeshVB.h: the static and skinned
// vertices, the pieces' indices and texture slots, mPrimitiveType at +0x11c).

using System.Buffers.Binary;
using Godot;
using OnslaughtRebuild.Parity.Game;
using OnslaughtRebuild.Parity.Maths;
using OnslaughtRebuild.Parity.Mesh;
using OnslaughtRebuild.Parity.Things;

namespace OnslaughtRebuild.Host;

/// <summary>
/// Things' meshes as Godot geometry, from each part's vertex buffers as the PC renderer draws them: a static vertex is
/// 0x24 bytes (position at 0, diffuse at 0x18, UV at 0x1c), a skinned one 0x30 (diffuse at 0x24, UV at 0x28); the
/// pieces' 16-bit indices form a list or strip. Each piece takes its first texture layer. Parts sit at the mesh's rest
/// pose (frame 0, as CMeshPose::Build builds it with no subject); one Godot mesh per retail mesh, placed per thing.
/// Further texture layers, blend modes, texture animation, skinning and the motion controllers' poses come later.
/// </summary>
public sealed class MeshView(TextureLibrary textures, Landscape.TerrainTexture map, HaloRemaster? remaster = null) : IDisposable
{
    private readonly Dictionary<(MeshData, bool), ArrayMesh?> _built = [];
    private readonly Dictionary<(MeshData, int), ArrayMesh?> _builtParts = [];
    private readonly Dictionary<(ImageTexture? Albedo, bool Tree), ShaderMaterial> _classicMaterialPool = [];
    private readonly Dictionary<(ImageTexture? Albedo, bool Tree), ShaderMaterial> _remasterMaterialPool = [];
    private readonly Dictionary<ulong, ShaderMaterial> _targetBoxMaterialPool = [];
    private readonly Dictionary<ArrayMesh, ImageTexture?[]> _surfaceAlbedos = new(ReferenceEqualityComparer.Instance);
    private readonly bool _textureOnly = System.Environment.GetEnvironmentVariable("HOST_TEXTURE_ONLY") == "1";
    private readonly bool _litOnly = System.Environment.GetEnvironmentVariable("HOST_DEBUG") == "lit";
    private readonly int _debugView = System.Environment.GetEnvironmentVariable("HOST_DEBUG") switch { "normal" => 1, "colour" => 2, "grey" => 3, _ => 0 };
    private readonly bool _flipSun = System.Environment.GetEnvironmentVariable("HOST_FLIP_SUN") == "1";
    private bool _disposed;

    public int UniqueClassicMaterials => _classicMaterialPool.Count;
    public int UniqueRemasterMaterials => _remasterMaterialPool.Count;

    /// <summary>
    /// CState's default render state: the vertex colour is the material's diffuse and ambient (D3DMCS_COLOR1). D3D lights
    /// it with the ambient render state (the map's ambient) and two directional lights, the sun and the anti-sun
    /// (CEngine::SetupLights; each byte / 256). The lights carry no ambient for meshes: CRenderInfo::Apply passes
    /// ApplyLight(i, FALSE) (renderinfo.cpp:244); only the landscape applies them with ambient. The texture modulates the
    /// result, doubled (USE_MODULATE_2X).
    /// </summary>
    private const string Shader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, fog_disabled;
        vec3 to_linear(vec3 c) {
            vec3 cl = clamp(c, 0.0, 1.0);
            vec3 lo = cl / 12.92;
            vec3 hi = pow((cl + 0.055) / 1.055, vec3(2.4));
            return mix(lo, hi, step(vec3(0.04045), cl));
        }
        // D3D's EXP table fog (FOGTABLEMODE 1, the level's colour and density) blended in gamma space as retail does.
        uniform vec3 fog_colour;
        uniform float fog_density;
        vec3 fogged(vec3 c, float depth) { return mix(fog_colour, c, clamp(exp(-fog_density * depth), 0.0, 1.0)); }
        uniform sampler2D albedo : filter_linear_mipmap, repeat_enable;
        uniform bool textured;
        uniform bool texture_only;
        uniform bool lit_only;
        uniform int debug_view;
        varying vec3 world_normal;
        uniform vec3 ambient;
        uniform vec3 sun;
        uniform vec3 anti_sun;
        uniform vec3 sun_dir;
        varying vec3 lit;
        void vertex() {
            vec3 n = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
            vec3 l = ambient + sun * max(dot(n, -sun_dir), 0.0) + anti_sun * max(dot(n, sun_dir), 0.0);
            lit = clamp(COLOR.rgb * l, 0.0, 1.0);
            world_normal = n;
        }
        void fragment() {
            vec4 t = textured ? texture(albedo, UV) : vec4(1.0);
            ALBEDO = debug_view == 3 ? to_linear(vec3(0.5))
                : debug_view == 1 ? to_linear(world_normal * 0.5 + 0.5)
                : debug_view == 2 ? to_linear(COLOR.rgb)
                : lit_only ? to_linear(lit) : texture_only ? to_linear(t.rgb)
                : to_linear(fogged(clamp(t.rgb * lit * 2.0, 0.0, 1.0), -VERTEX.z));
            ALPHA = t.a * COLOR.a;
            ALPHA_SCISSOR_THRESHOLD = 0.5;
        }
        """;

    private const string RemasterShader = """
        shader_type spatial;
        render_mode cull_disabled;
        vec3 srgb_to_linear(vec3 c) {
            vec3 cl = clamp(c, 0.0, 1.0);
            vec3 lo = cl / 12.92;
            vec3 hi = pow((cl + 0.055) / 1.055, vec3(2.4));
            return mix(lo, hi, step(vec3(0.04045), cl));
        }
        uniform sampler2D albedo : filter_linear_mipmap_anisotropic, repeat_enable;
        uniform bool textured;
        uniform bool is_tree;
        varying vec3 world_normal;
        void vertex() {
            world_normal = normalize((MODEL_MATRIX * vec4(NORMAL, 0.0)).xyz);
        }
        void fragment() {
            vec4 t = textured ? texture(albedo, UV) : vec4(1.0);
            ALPHA = t.a * COLOR.a;
            ALPHA_SCISSOR_THRESHOLD = 0.45;
            vec3 base_srgb = clamp(t.rgb * COLOR.rgb, 0.0, 1.0);
            vec3 base_lin = srgb_to_linear(base_srgb);

            if (is_tree) {
                ALBEDO = base_lin;
                METALLIC = 0.0;
                ROUGHNESS = 0.88;
                SPECULAR = 0.20;
                BACKLIGHT = base_lin * 0.16;
            } else {
                // Subtle micro-bump from retail texture panel/rivet luminance via screen-space cotangent frame.
                if (textured) {
                    vec2 tex_step = 1.0 / max(vec2(textureSize(albedo, 0)), vec2(64.0));
                    float hL = dot(texture(albedo, UV - vec2(tex_step.x, 0.0)).rgb, vec3(0.299, 0.587, 0.114));
                    float hR = dot(texture(albedo, UV + vec2(tex_step.x, 0.0)).rgb, vec3(0.299, 0.587, 0.114));
                    float hD = dot(texture(albedo, UV - vec2(0.0, tex_step.y)).rgb, vec3(0.299, 0.587, 0.114));
                    float hU = dot(texture(albedo, UV + vec2(0.0, tex_step.y)).rgb, vec3(0.299, 0.587, 0.114));
                    vec3 dp1 = dFdx(VERTEX);
                    vec3 dp2 = dFdy(VERTEX);
                    vec2 duv1 = dFdx(UV);
                    vec2 duv2 = dFdy(UV);
                    vec3 dp2perp = cross(dp2, NORMAL);
                    vec3 dp1perp = cross(NORMAL, dp1);
                    vec3 T = dp2perp * duv1.x + dp1perp * duv2.x;
                    vec3 B = dp2perp * duv1.y + dp1perp * duv2.y;
                    float invmax = inversesqrt(max(dot(T, T), dot(B, B)) + 1e-6);
                    float dist_fade = 1.0 - smoothstep(30.0, 140.0, length(VERTEX));
                    float bump_strength = 0.22 * dist_fade;
                    vec3 n_pert = NORMAL - (T * invmax) * ((hR - hL) * bump_strength) - (B * invmax) * ((hU - hD) * bump_strength);
                    if (length(n_pert) > 0.001) {
                        NORMAL = normalize(n_pert);
                    }
                }

                float luma = dot(base_srgb, vec3(0.299, 0.587, 0.114));
                float max_c = max(max(base_srgb.r, base_srgb.g), base_srgb.b);
                float min_c = min(min(base_srgb.r, base_srgb.g), base_srgb.b);
                float chroma = max_c - min_c;

                // Painted military Forseti alloy: keep cobalt-blue diffuse albedo rich and readable on backlit
                // shadow faces while catching golden-hour rim reflections via satin metallic + subtle clearcoat.
                ALBEDO = base_lin;
                METALLIC = clamp(0.10 + chroma * 0.16 + smoothstep(0.50, 0.84, luma) * 0.10, 0.08, 0.26);
                ROUGHNESS = clamp(0.54 - chroma * 0.16 - luma * 0.10, 0.30, 0.70);
                SPECULAR = 0.56;
                CLEARCOAT = clamp(0.14 + chroma * 0.32, 0.06, 0.34);
                CLEARCOAT_ROUGHNESS = 0.26;

                // Subtle arctic hemisphere sky + snow-bounce GI floor (well below bloom threshold) so backlit
                // shadow sides keep crisp painted panel/armor legibility without washing out sunlit contrast.
                float up_factor = clamp(world_normal.y * 0.5 + 0.5, 0.0, 1.0);
                vec3 bounce_tint = mix(vec3(0.050, 0.068, 0.100), vec3(0.025, 0.040, 0.068), up_factor);
                vec3 gi_fill = base_lin * bounce_tint;

                // Subtle HDR emissive glow on authentic warm reactor cores & bright energy strips only.
                float warm_glow = smoothstep(0.76, 0.96, base_srgb.r)
                    * smoothstep(0.48, 0.86, base_srgb.g)
                    * smoothstep(0.20, 0.46, base_srgb.r - base_srgb.b);
                float cool_glow = smoothstep(0.88, 0.99, base_srgb.b)
                    * smoothstep(0.76, 0.96, base_srgb.g)
                    * smoothstep(0.22, 0.48, base_srgb.b - base_srgb.r);
                float emissive_mask = max(warm_glow * 2.6, cool_glow * 0.95);
                EMISSION = gi_fill + base_lin * emissive_mask;
            }
        }
        """;

    private Shader? _shader;
    private Shader? _remasterShader;
    private bool _loggedSun;

    /// <summary>
    /// A retained view of one level. Update only after the parity core has rendered its Present: the view consumes its
    /// cached poses and never calls Rendered, EvaluatePose, Update or a motion-controller hook. Those calls can change
    /// collision caches, controller state and particle/random state and belong to the core's one render pass.
    /// </summary>
    public LiveSet CreateLive(Node3D parent) => new(this, parent);

    public sealed class LiveSet : IDisposable
    {
        private readonly MeshView _owner;
        private readonly Node3D _parent;
        private readonly Dictionary<Thing, LiveEntry> _things = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<IRenderSubject, MeshData> _drawnMeshes = new(ReferenceEqualityComparer.Instance);
        private readonly HashSet<Thing> _seen = new(ReferenceEqualityComparer.Instance);
        private LiveEntry? _cockpit;
        private bool _disposed;
        private bool _warnedMissingPose;

        internal LiveSet(MeshView owner, Node3D parent)
        {
            _owner = owner;
            _parent = parent;
        }

        public int ThingCount => _things.Count;
        public int PartCount => _things.Values.Sum(e => e.Parts.Count) + (_cockpit?.Parts.Count ?? 0);

        public void Update(LevelSession session)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _drawnMeshes.Clear();
            if (session.Context.Particles is { } particles)
            {
                // The pose arrays belong to the mesh selected by the core's RenderMesh, including its chain LOD.
                // Do not interpret a low-detail pose using the high-detail mesh's unrelated part numbers.
                foreach ((IRenderSubject subject, float lod, bool drawn) in particles.World.MeshLog)
                {
                    RenderThing? rt = subject switch { Thing t => t.RenderThing, Cockpit c => c.RenderThing, _ => null };
                    if (drawn && rt?.MeshOrNull is { } mesh)
                    {
                        if (mesh.NextInChain is { } medium && lod > 10.0f)
                        {
                            mesh = medium;
                            if (mesh.NextInChain is { } low && lod > 20.0f)
                            {
                                mesh = low;
                            }
                        }

                        _drawnMeshes[subject] = mesh;
                    }
                }
            }

            _seen.Clear();
            foreach (Thing thing in session.Context.World.Things.ToList())
            {
                if (thing.RenderThing is not { MeshOrNull: { NumParts: > 0 } } rt)
                {
                    continue;
                }

                _seen.Add(thing);
                if (!_things.TryGetValue(thing, out LiveEntry? entry))
                {
                    entry = new LiveEntry();
                    _things.Add(thing, entry);
                }

                bool visible = (thing.Flags & (ThingFlags.Invisible | ThingFlags.DontRender)) == 0
                    && !(thing is Building && thing.IsDying)
                    && !(thing is BattleEngine be && session.Context.Particles is { } lp && !lp.World.BattleEngineDrawn(be));
                UpdateEntry(entry, rt, thing, visible, session.Game.Loop.Fraction);
            }

            foreach (Thing removed in _things.Keys.Where(t => !_seen.Contains(t)).ToArray())
            {
                Release(_things[removed]);
                _things.Remove(removed);
            }

            RenderThing? cockpit = session.Game.GetPlayer(0) is { CurrentView: PlayerView.FirstPerson,
                BattleEngine: BattleEngine { IsDying: false, Cockpit: { ShouldRender: true, RenderThing: { MeshOrNull: not null } crt } } }
                ? crt : null;
            if (cockpit is not null)
            {
                _cockpit ??= new LiveEntry();
                UpdateEntry(_cockpit, cockpit, null, true, session.Game.Loop.Fraction);
            }
            else if (_cockpit?.Root is { } oldCockpit)
            {
                oldCockpit.Visible = false;
            }
        }

        private void UpdateEntry(LiveEntry entry, RenderThing rt, Thing? thing, bool visible, float fraction)
        {
            if (!visible)
            {
                if (entry.Root is { } hidden)
                {
                    hidden.Visible = false;
                }

                return;
            }

            bool drawn = _drawnMeshes.TryGetValue(rt.Subject, out MeshData? selected);
            MeshData mesh = selected ?? rt.Mesh;
            var mech = (thing as BattleEngine)?.MotionController;
            bool cached = drawn && rt.Pose is { LastFrame: >= 0 } pose
                && mesh.Parts.All(p => p.PartNumber >= 0 && p.PartNumber < pose.NumParts);
            bool bones = mech is not null && mesh.Parts.All(p => mech.GetPartTransform(p.PartNumber, fraction) is not null);
            bool parts = thing is not OnslaughtRebuild.Parity.Things.Tree && (bones || cached);
            bool tree = thing is OnslaughtRebuild.Parity.Things.Tree;

            if (entry.Root is null || !ReferenceEquals(entry.Mesh, mesh) || entry.PartMode != parts || entry.Tree != tree)
            {
                Release(entry);
                entry.Mesh = mesh;
                entry.PartMode = parts;
                entry.Tree = tree;
                entry.Root = new Node3D { Name = mesh.HeaderName };
                _parent.AddChild(entry.Root);
                if (parts)
                {
                    foreach (MeshPart part in mesh.Parts)
                    {
                        if (!_owner._builtParts.TryGetValue((mesh, part.PartNumber), out ArrayMesh? partMesh))
                        {
                            partMesh = _owner.BuildMesh(mesh, part.PartNumber);
                            _owner._builtParts[(mesh, part.PartNumber)] = partMesh;
                        }

                        if (partMesh is not null)
                        {
                            var node = new MeshInstance3D { Mesh = partMesh, Name = part.Name, CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided };
                            entry.Root.AddChild(node);
                            entry.Parts.Add(part.PartNumber, node);
                        }
                    }
                }
                else
                {
                    if (!_owner._built.TryGetValue((mesh, tree), out ArrayMesh? whole))
                    {
                        whole = _owner.BuildMesh(mesh, -1, tree);
                        _owner._built[(mesh, tree)] = whole;
                    }

                    if (whole is not null)
                    {
                        entry.Root.AddChild(new MeshInstance3D { Mesh = whole, CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided });
                    }

                    if (thing is not OnslaughtRebuild.Parity.Things.Tree && !_warnedMissingPose)
                    {
                        _warnedMissingPose = true;
                        GD.Print("HOST: live mesh without a core-drawn pose uses the snapshot's whole/rest mesh; distant imposters remain unsupported");
                    }
                }
            }

            entry.Root.Visible = true;
            if (!parts)
            {
                // Trees share NoSubject (origin/identity); their instance placement is the Thing's, as in BuildWhole.
                // Other subjects retain their interpolated render placement, including the cockpit fallback.
                entry.Root.Transform = thing is OnslaughtRebuild.Parity.Things.Tree instance
                    ? Place(instance.Pos, instance.GetOrientation())
                    : Place(rt.Subject.RenderPos, rt.Subject.RenderOrientation);
                return;
            }

            FVector subjectPos = rt.Subject.RenderPos;
            FMatrix subjectOri = rt.Subject.RenderOrientation;
            foreach ((int number, MeshInstance3D node) in entry.Parts)
            {
                if (bones && mech!.GetPartTransform(number, fraction) is { } bone)
                {
                    node.Visible = true;
                    node.Transform = Place(bone.Pos, bone.Ori);
                }
                else
                {
                    // Read only: the core has already built this pose and applied all controller hooks.
                    MeshPose read = rt.Pose!;
                    node.Visible = (read.Frames[number] & 1) == 0;
                    node.Transform = Place(subjectPos + subjectOri.Transform(read.Positions[number]),
                        subjectOri.Multiply(read.Orientations[number]));
                }
            }
        }

        private static void Release(LiveEntry entry)
        {
            if (entry.Root is { } root)
            {
                root.GetParent()?.RemoveChild(root);
                root.Free();
                entry.Root = null;
            }

            entry.Parts.Clear();
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            foreach (LiveEntry entry in _things.Values)
            {
                Release(entry);
            }

            _things.Clear();
            _seen.Clear();
            _drawnMeshes.Clear();
            if (_cockpit is { } cockpit)
            {
                Release(cockpit);
                _cockpit = null;
            }
        }

        private sealed class LiveEntry
        {
            public MeshData? Mesh;
            public Node3D? Root;
            public bool PartMode, Tree;
            public readonly Dictionary<int, MeshInstance3D> Parts = [];
        }
    }

    /// <summary>
    /// The thing's mesh as retail draws it: whole in its rest pose, or, for a thing with a motion controller, part by part
    /// at the controller's transforms between its last two rebuilds by the render <paramref name="fraction"/> (each part's
    /// vertices are in its own space, and retail sets each part's world matrix).
    /// </summary>
    public Node3D? Build(Thing thing, float fraction)
    {
        MeshData? mesh = thing.RenderThing?.MeshOrNull;
        if (mesh is null || mesh.NumParts == 0)
        {
            return null;
        }

        if (thing is BattleEngine { MotionController: { } mc })
        {
            var root = new Node3D { Name = mesh.HeaderName };
            foreach (MeshPart part in mesh.Parts)
            {
                if (mc.GetPartTransform(part.PartNumber, fraction) is not { } t)
                {
                    root.Free();
                    return BuildWhole(thing, mesh);
                }

                if (!_builtParts.TryGetValue((mesh, part.PartNumber), out ArrayMesh? partMesh))
                {
                    partMesh = BuildMesh(mesh, part.PartNumber);
                    _builtParts[(mesh, part.PartNumber)] = partMesh;
                }

                if (partMesh is not null)
                {
                    root.AddChild(new MeshInstance3D { Mesh = partMesh, Name = part.Name, Transform = Place(t.Pos, t.Ori), CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided });
                }
            }

            return root;
        }

        return BuildWhole(thing, mesh);
    }

    private MeshInstance3D? BuildWhole(Thing thing, MeshData mesh)
    {
        bool tree = thing is OnslaughtRebuild.Parity.Things.Tree;
        if (!_built.TryGetValue((mesh, tree), out ArrayMesh? built))
        {
            built = BuildMesh(mesh, -1, tree);
            _built[(mesh, tree)] = built;
        }

        if (built is null)
        {
            return null;
        }

        return new MeshInstance3D { Mesh = built, Name = mesh.HeaderName, Transform = Place(thing.Pos, thing.GetOrientation()), CastShadow = GeometryInstance3D.ShadowCastingSetting.DoubleSided };
    }

    /// <summary>
    /// A render thing drawn part by part at its pose (the cockpit, whose animation moves its parts): each part's world
    /// transform from the core's EvaluatePose.
    /// </summary>
    public Node3D? BuildPosed(RenderThing rt, MeshTransformStatics statics)
    {
        MeshData mesh = rt.Mesh;
        var root = new Node3D { Name = mesh.HeaderName };
        foreach (MeshPart part in mesh.Parts)
        {
            if (!_builtParts.TryGetValue((mesh, part.PartNumber), out ArrayMesh? partMesh))
            {
                partMesh = BuildMesh(mesh, part.PartNumber);
                _builtParts[(mesh, part.PartNumber)] = partMesh;
            }

            if (partMesh is null)
            {
                continue;
            }

            MeshPose.EvaluatePose(mesh, rt.Pose, rt.Subject, part, statics, out FVector pos, out FMatrix ori, local: false, force: false);
            root.AddChild(new MeshInstance3D { Mesh = partMesh, Name = part.Name, Transform = Place(pos, ori) });
        }

        return root;
    }

    /// <summary>A mesh whole in its rest pose, built once (null when it has nothing to draw).</summary>
    public ArrayMesh? Whole(MeshData mesh)
    {
        if (!_built.TryGetValue((mesh, false), out ArrayMesh? built))
        {
            built = BuildMesh(mesh);
            _built[(mesh, false)] = built;
        }

        return built;
    }

    /// <summary>A mesh at a placement (the cockpit: its render position and orientation), whole in its rest pose.</summary>
    public MeshInstance3D? BuildAt(MeshData mesh, FVector pos, FMatrix ori)
    {
        if (!_built.TryGetValue((mesh, false), out ArrayMesh? built))
        {
            built = BuildMesh(mesh);
            _built[(mesh, false)] = built;
        }

        return built is null ? null : new MeshInstance3D { Mesh = built, Name = mesh.HeaderName, Transform = Place(pos, ori) };
    }

    /// <summary>A retail position and orientation as a Godot transform (the frame's mirror on both sides).</summary>
    public static Transform3D Place(FVector pos, FMatrix ori)
    {
        static FVector ToRetail(Vector3 g) => new(g.X, -g.Z, -g.Y);
        Vector3 Column(Vector3 axis) => Host.ToGodot(ori.Transform(ToRetail(axis)));
        return new Transform3D(new Basis(Column(Vector3.Right), Column(Vector3.Up), Column(Vector3.Back)), Host.ToGodot(pos));
    }

    /// <summary>
    /// Pre-warms pooled classic and remastered mesh materials for every loaded mesh texture in the level (including LOD
    /// chains) so live spawns, explosions, and LOD switches allocate zero new ShaderMaterials mid-combat.
    /// Read-only over static mesh texture slots; touches no simulation state.
    /// </summary>
    public void PrewarmMaterials(LevelSession session)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var seen = new HashSet<(MeshData, bool)>();
        foreach (Thing thing in session.Context.World.Things.ToList())
        {
            if (thing.RenderThing?.MeshOrNull is not { } rootMesh)
            {
                continue;
            }

            bool isTree = thing is OnslaughtRebuild.Parity.Things.Tree;
            for (MeshData? m = rootMesh; m is not null; m = m.NextInChain)
            {
                if (!seen.Add((m, isTree)))
                {
                    continue;
                }

                // Always prewarm untextured fallback + every texture referenced by this mesh.
                GetOrCreateMaterials(null, isTree);
                foreach (var slot in m.Textures)
                {
                    if (!string.IsNullOrEmpty(slot.TextureName))
                    {
                        ImageTexture? img = textures.Get(slot.TextureName);
                        GetOrCreateMaterials(img, isTree);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Returns pooled unshaded TargetBox materials for each surface of <paramref name="built"/>, using the HUD box's
    /// fixed lighting and zero fog without calling Duplicate() or depending on the active Remaster material.
    /// </summary>
    internal ShaderMaterial[] GetTargetBoxMaterials(ArrayMesh built)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        int count = built.GetSurfaceCount();
        var result = new ShaderMaterial[count];
        _surfaceAlbedos.TryGetValue(built, out ImageTexture?[]? albedos);
        for (int i = 0; i < count; i++)
        {
            ImageTexture? image = albedos is not null && i < albedos.Length ? albedos[i] : null;
            result[i] = GetOrCreateTargetBoxMaterial(image);
        }

        return result;
    }

    private ShaderMaterial GetOrCreateTargetBoxMaterial(ImageTexture? image)
    {
        ulong key = image is not null ? image.GetInstanceId() : 0UL;
        if (_targetBoxMaterialPool.TryGetValue(key, out ShaderMaterial? cached))
        {
            return cached;
        }

        _shader ??= new Shader { Code = Shader };
        var mat = new ShaderMaterial { Shader = _shader };
        mat.SetShaderParameter("textured", image is not null);
        mat.SetShaderParameter("texture_only", false);
        mat.SetShaderParameter("lit_only", false);
        mat.SetShaderParameter("debug_view", 0);
        if (image is not null)
        {
            mat.SetShaderParameter("albedo", image);
        }

        mat.SetShaderParameter("ambient", new Vector3(0x60, 0x60, 0x60) / 255.0f);
        mat.SetShaderParameter("sun", new Vector3(40, 40, 40) / 255.0f);
        mat.SetShaderParameter("anti_sun", Vector3.Zero);
        mat.SetShaderParameter("sun_dir", Host.ToGodot(new FVector(1.0f, 1.0f, -1.0f)).Normalized());
        mat.SetShaderParameter("fog_colour", Vector3.Zero);
        mat.SetShaderParameter("fog_density", 0.0f);
        _targetBoxMaterialPool[key] = mat;
        return mat;
    }

    private (ShaderMaterial Classic, ShaderMaterial? Remaster) GetOrCreateMaterials(ImageTexture? image, bool tree)
    {
        (ImageTexture?, bool) key = (image, tree);
        if (!_classicMaterialPool.TryGetValue(key, out ShaderMaterial? material))
        {
            _shader ??= new Shader { Code = Shader };
            static Vector3 Bytes(uint c, float scale) => new Vector3((c >> 16) & 255, (c >> 8) & 255, c & 255) * scale;
            (float sx, float sy, float sz) = map.SunPos;
            Vector3 sunDir = Host.ToGodot(new FVector(-sx, -sy, -sz)).Normalized();
            if (_flipSun)
            {
                sunDir = -sunDir;
            }
            if (!_loggedSun)
            {
                _loggedSun = true;
                GD.Print($"HOST: sun pos ({sx}, {sy}, {sz}), light direction (Godot) {sunDir}; ambient {map.Ambient:x8} sun {map.Sun:x8} anti {map.AntiSun:x8}");
            }

            material = new ShaderMaterial { Shader = _shader };
            material.SetShaderParameter("textured", image is not null);
            material.SetShaderParameter("texture_only", _textureOnly);
            material.SetShaderParameter("lit_only", _litOnly);
            material.SetShaderParameter("debug_view", _debugView);
            if (image is not null)
            {
                material.SetShaderParameter("albedo", image);
            }

            if (tree)
            {
                static float Channel(uint c, int shift) => ((c >> shift) & 255) / 256.0f;
                uint amb = map.Ambient;
                uint sunColour = map.Sun;
                float sr = Channel(sunColour, 16) * 0.25f;
                float sb = Channel(sunColour, 0) * 0.25f;
                float red = (Channel(amb, 16) * 0.75f) + sr;
                float green = (Channel(amb, 8) * 0.75f) + sb;
                float blue = (Channel(amb, 0) * 0.75f) + sb;
                uint ambient = ((uint)(int)(red * 255.0f) << 16) | ((uint)(int)(green * 255.0f) << 8) | (uint)(int)(blue * 255.0f);
                material.SetShaderParameter("ambient", Bytes(ambient, 1 / 255f));
                material.SetShaderParameter("sun", Bytes(sunColour, 1 / 256f) * 0.1f);
                material.SetShaderParameter("anti_sun", Bytes(map.AntiSun, 1 / 256f));
                material.SetShaderParameter("sun_dir", Host.ToGodot(new FVector(0, 0, 1.0f)).Normalized());
            }
            else
            {
                material.SetShaderParameter("ambient", Bytes(map.Ambient, 1 / 255f));
                material.SetShaderParameter("sun", Bytes(map.Sun, 1 / 256f));
                material.SetShaderParameter("anti_sun", Bytes(map.AntiSun, 1 / 256f));
                material.SetShaderParameter("sun_dir", sunDir);
            }

            material.SetShaderParameter("fog_colour", Bytes(map.Fog, 1 / 255f));
            material.SetShaderParameter("fog_density", map.FogDensity);
            _classicMaterialPool[key] = material;
        }

        ShaderMaterial? rmat = null;
        if (remaster is not null && !_remasterMaterialPool.TryGetValue(key, out rmat))
        {
            _remasterShader ??= new Shader { Code = RemasterShader };
            rmat = new ShaderMaterial { Shader = _remasterShader };
            rmat.SetShaderParameter("textured", image is not null);
            rmat.SetShaderParameter("is_tree", tree);
            if (image is not null)
            {
                rmat.SetShaderParameter("albedo", image);
            }

            _remasterMaterialPool[key] = rmat;
            remaster.RegisterMaterialPair(material, rmat);
        }

        return (material, rmat);
    }

    private ArrayMesh? BuildMesh(MeshData mesh, int onlyPart = -1, bool tree = false)
    {
        var pose = new MeshPose(mesh.NumParts);
        pose.Build(new FVector(0, 0, 0), FMatrix.Identity, mesh.Parts[0], null, 0);
        var surfaces = new Dictionary<string, SurfaceTool>();
        try
        {
            foreach (MeshPart part in mesh.Parts)
            {
                MeshVertexBuffer? vb = part.GetMeshDataPart()?.VertexBuffer;
                if (vb is null || vb.Vertices.Length == 0)
                {
                    continue;
                }

                int stride = vb.Stride;
                bool skinned = stride == 0x30;
                int primitive = BinaryPrimitives.ReadInt32LittleEndian(vb.Record.AsSpan(0x11c));
                if (onlyPart >= 0 && part.PartNumber != onlyPart)
                {
                    continue;
                }

                // One part alone is built in its own space; the whole mesh in its rest pose.
                FMatrix partOri = onlyPart >= 0 ? FMatrix.Identity : pose.Orientations[part.PartNumber];
                FVector partPos = onlyPart >= 0 ? new FVector(0, 0, 0) : pose.Positions[part.PartNumber];
                int count = vb.Vertices.Length / stride;
                foreach (MeshVertexBufferPiece piece in vb.Pieces)
                {
                    int slot = piece.TextureIndices[0];
                    string texture = slot >= 0 && slot < mesh.Textures.Count ? mesh.Textures[slot].TextureName : "";
                    if (!surfaces.TryGetValue(texture, out SurfaceTool? st))
                    {
                        st = new SurfaceTool();
                        st.Begin(Mesh.PrimitiveType.Triangles);
                        surfaces[texture] = st;
                    }

                    void Corner(int v)
                    {
                        ReadOnlySpan<byte> r = vb.Vertices.AsSpan(v * stride, stride);
                        var local = new FVector(BinaryPrimitives.ReadSingleLittleEndian(r), BinaryPrimitives.ReadSingleLittleEndian(r[4..]),
                            BinaryPrimitives.ReadSingleLittleEndian(r[8..]));
                        uint diffuse = BinaryPrimitives.ReadUInt32LittleEndian(r[(skinned ? 0x24 : 0x18)..]);
                        ReadOnlySpan<byte> nr = r[(skinned ? 0x18 : 0x0c)..];
                        var normal = new FVector(BinaryPrimitives.ReadSingleLittleEndian(nr), BinaryPrimitives.ReadSingleLittleEndian(nr[4..]),
                            BinaryPrimitives.ReadSingleLittleEndian(nr[8..]));
                        st.SetNormal(Host.ToGodot(partOri.Transform(normal)));
                        int uv = skinned ? 0x28 : 0x1c;
                        st.SetColor(new Color(((diffuse >> 16) & 255) / 255f, ((diffuse >> 8) & 255) / 255f, (diffuse & 255) / 255f,
                            (diffuse >> 24) / 255f));
                        st.SetUV(new Vector2(BinaryPrimitives.ReadSingleLittleEndian(r[uv..]), BinaryPrimitives.ReadSingleLittleEndian(r[(uv + 4)..])));
                        st.AddVertex(Host.ToGodot(partOri.Transform(local) + partPos));
                    }

                    ushort[] ix = piece.Indices;
                    for (int k = 0; k < piece.NumPrimitives; k++)
                    {
                        (int a, int b, int c) = primitive == 4
                            ? (k & 1) == 0 ? (ix[k], ix[k + 1], ix[k + 2]) : (ix[k + 1], ix[k], ix[k + 2])
                            : (ix[3 * k], ix[(3 * k) + 1], ix[(3 * k) + 2]);
                        if (a >= count || b >= count || c >= count || a == b || b == c || a == c)
                        {
                            continue;
                        }

                        // The mirror into Godot's frame reverses the winding: drawn a, c, b.
                        Corner(a);
                        Corner(c);
                        Corner(b);
                    }
                }
            }

            var result = new ArrayMesh();
            var surfaceAlbedos = new List<ImageTexture?>(surfaces.Count);
            foreach ((string texture, SurfaceTool st) in surfaces)
            {
                using Godot.Collections.Array arrays = st.CommitToArrays();
                if (((Vector3[])arrays[(int)Mesh.ArrayType.Vertex]).Length == 0)
                {
                    continue;
                }

                result.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                ImageTexture? image = texture.Length > 0 ? textures.Get(texture) : null;
                surfaceAlbedos.Add(image);
                (ShaderMaterial material, ShaderMaterial? rmat) = GetOrCreateMaterials(image, tree);
                int surfIdx = result.GetSurfaceCount() - 1;
                result.SurfaceSetMaterial(surfIdx, material);
                if (remaster is not null && rmat is not null)
                {
                    remaster.RegisterSurface(result, surfIdx, material, rmat);
                }
            }

            if (result.GetSurfaceCount() == 0)
            {
                result.Dispose();
                return null;
            }

            _surfaceAlbedos[result] = [.. surfaceAlbedos];
            return result;
        }
        finally
        {
            foreach (SurfaceTool st in surfaces.Values)
            {
                st.Dispose();
            }
        }
    }

    /// <summary>Disposes cached meshes, their materials and the shared mesh shader; call after LiveSet and TargetBoxView.</summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        static void ReleaseMesh(ArrayMesh? mesh)
        {
            if (mesh is null)
            {
                return;
            }

            for (int i = 0; i < mesh.GetSurfaceCount(); i++)
            {
                mesh.SurfaceSetMaterial(i, null);
            }

            mesh.Dispose();
        }

        foreach (ArrayMesh? built in _built.Values) ReleaseMesh(built);
        foreach (ArrayMesh? part in _builtParts.Values) ReleaseMesh(part);
        _built.Clear();
        _builtParts.Clear();
        _surfaceAlbedos.Clear();
        foreach (ShaderMaterial mat in _classicMaterialPool.Values)
        {
            if (GodotObject.IsInstanceValid(mat)) mat.Dispose();
        }
        _classicMaterialPool.Clear();
        foreach (ShaderMaterial mat in _remasterMaterialPool.Values)
        {
            if (GodotObject.IsInstanceValid(mat)) mat.Dispose();
        }
        _remasterMaterialPool.Clear();
        foreach (ShaderMaterial mat in _targetBoxMaterialPool.Values)
        {
            if (GodotObject.IsInstanceValid(mat)) mat.Dispose();
        }
        _targetBoxMaterialPool.Clear();
        _shader?.Dispose();
        _shader = null;
        _remasterShader?.Dispose();
        _remasterShader = null;
    }
}
