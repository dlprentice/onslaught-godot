// SPDX-License-Identifier: GPL-3.0-only
// The water as retail draws it without the GeForce FX shader path (GEFORCE_FX_POWER defaults to 0, and CSystem::Init
// then clears EXTRA_GEFORCE_FX_FEATURES, so no mirror texture exists): CDXWater::Render's water_method 2 grid. Adapted
// from onslaught-decomp src/DXWater.cpp (Load 0055b230, BuildGrid 0055b440, Render 0055b6c0, WATER_ADVANCE); the stage states,
// matrices and textures were checked against the port's D3D log of Present 30 (draw 223).

using Godot;
using OnslaughtRebuild.Host.Landscape;
using OnslaughtRebuild.Parity.Maths;

namespace OnslaughtRebuild.Host;

/// <summary>
/// The water grid: 25 x 25 vertices 64 apart around the camera at the water level, each fading out with its distance
/// (alpha 500 - |xy| / 736 * 500, clamped), UVs the grid's own x and y. Three fixed-function stages: the caustic times
/// the water colour (TFACTOR), times the caustic again, plus the reflection, each through its own texture matrix; lighting
/// off, blended by the vertex alpha, then D3D's EXP fog.
/// </summary>
public static class WaterView
{
    private const float GridStart = -768.0f;
    private const float GridFade = 1.0f / 736.0f;
    private const int GridSide = 25;
    private const float GridStep = 64.0f;
    private const float Pi = 3.14159265358979f;

    private const string Shader = """
        shader_type spatial;
        render_mode unshaded, cull_disabled, fog_disabled, blend_mix, depth_draw_always;
        vec3 srgb_to_linear(vec3 c) {
            vec3 cl = clamp(c, 0.0, 1.0);
            vec3 lo = cl / 12.92;
            vec3 hi = pow((cl + 0.055) / 1.055, vec3(2.4));
            return mix(lo, hi, step(vec3(0.04045), cl));
        }
        uniform sampler2D caustic : filter_linear_mipmap, repeat_enable;
        uniform sampler2D reflection : filter_linear_mipmap, repeat_enable;
        uniform vec3 water_colour;
        // Each texture matrix as D3D applies it to (u, v, 1) with TTFF_COUNT2: (u, v) . [_11 _12; _21 _22] + (_31, _32).
        uniform vec4 m0; uniform vec2 o0;
        uniform vec4 m1; uniform vec2 o1;
        uniform vec4 m2; uniform vec2 o2;
        uniform vec3 fog_colour;
        uniform float fog_density;
        varying vec2 grid;
        vec2 xf(vec2 uv, vec4 m, vec2 o) { return vec2(uv.x * m.x + uv.y * m.z, uv.x * m.y + uv.y * m.w) + o; }
        void vertex() { grid = UV; }
        void fragment() {
            vec3 c = texture(caustic, xf(grid, m0, o0)).rgb * water_colour;
            c = c * texture(caustic, xf(grid, m1, o1)).rgb;
            c = clamp(c + texture(reflection, xf(grid, m2, o2)).rgb, 0.0, 1.0);
            ALBEDO = srgb_to_linear(mix(fog_colour, c, clamp(exp(-fog_density * -VERTEX.z), 0.0, 1.0)));
            ALPHA = COLOR.a;
        }
        """;

    private const string RemasterShader = """
        shader_type spatial;
        render_mode cull_disabled, blend_mix, depth_draw_always;
        vec3 srgb_to_linear(vec3 c) {
            vec3 cl = clamp(c, 0.0, 1.0);
            vec3 lo = cl / 12.92;
            vec3 hi = pow((cl + 0.055) / 1.055, vec3(2.4));
            return mix(lo, hi, step(vec3(0.04045), cl));
        }
        uniform sampler2D caustic : filter_linear_mipmap, repeat_enable;
        uniform sampler2D reflection : filter_linear_mipmap, repeat_enable;
        uniform sampler2D depth_tex : hint_depth_texture, filter_linear_mipmap;
        uniform vec3 water_colour;
        uniform float water_phase;
        varying vec3 world_pos;
        float wave_height(vec2 p, float t) {
            float w = sin(p.x * 0.28 + p.y * 0.14 + t * 1.4) * 0.35;
            w += sin(p.x * -0.19 + p.y * 0.34 - t * 1.1) * 0.28;
            w += sin(p.x * 0.55 - p.y * 0.42 + t * 2.1) * 0.16;
            w += sin(p.x * 0.92 + p.y * 0.78 - t * 2.7) * 0.08;
            return w;
        }
        void vertex() {
            world_pos = (MODEL_MATRIX * vec4(VERTEX, 1.0)).xyz;
        }
        void fragment() {
            float t = water_phase + TIME * 0.85;
            vec2 wp = world_pos.xz;

            // Dual-layer animated normal ripples (analytic swells + retail caustic micro-detail).
            float eps = 0.25;
            float h0 = wave_height(wp, t);
            float hx = wave_height(wp + vec2(eps, 0.0), t) - h0;
            float hz = wave_height(wp + vec2(0.0, eps), t) - h0;
            vec2 cuv1 = wp * 0.055 + vec2(t * 0.03, -t * 0.02);
            vec2 cuv2 = wp * 0.085 + vec2(-t * 0.025, t * 0.035);
            float c1 = dot(texture(caustic, cuv1).rgb, vec3(0.3333));
            float c2 = dot(texture(caustic, cuv2).rgb, vec3(0.3333));
            float c1x = dot(texture(caustic, cuv1 + vec2(0.02, 0.0)).rgb, vec3(0.3333)) - c1;
            float c1z = dot(texture(caustic, cuv1 + vec2(0.0, 0.02)).rgb, vec3(0.3333)) - c1;
            float c2x = dot(texture(caustic, cuv2 + vec2(0.02, 0.0)).rgb, vec3(0.3333)) - c2;
            float c2z = dot(texture(caustic, cuv2 + vec2(0.0, 0.02)).rgb, vec3(0.3333)) - c2;

            float dist_fade = 1.0 - smoothstep(140.0, 620.0, length(VERTEX));
            vec3 wn = normalize(vec3(
                -(hx * 0.35 + (c1x + c2x) * 0.65) * dist_fade,
                1.0,
                -(hz * 0.35 + (c1z + c2z) * 0.65) * dist_fade
            ));
            NORMAL = normalize((VIEW_MATRIX * vec4(wn, 0.0)).xyz);

            // Scene depth for subtle coastal absorption & shoreline foam.
            float raw_depth = texture(depth_tex, SCREEN_UV).r;
            vec4 ndc = vec4(SCREEN_UV * 2.0 - 1.0, raw_depth, 1.0);
            vec4 vp = INV_PROJECTION_MATRIX * ndc;
            vp.xyz /= max(abs(vp.w), 1e-5) * sign(vp.w);
            float water_depth = max((-vp.z) - (-VERTEX.z), 0.0);

            float shallow = exp(-water_depth * 0.28);
            float foam_noise = clamp((c1 * 0.6 + c2 * 0.6), 0.0, 1.0);
            float foam = smoothstep(1.35, 0.05, water_depth) * smoothstep(0.28, 0.65, foam_noise + (1.0 - min(water_depth, 1.0)) * 0.45);

            // Schlick Fresnel sky reflection blending with arctic deep/shallow water tint.
            float ndv = clamp(dot(NORMAL, VIEW), 0.0, 1.0);
            float fresnel = 0.04 + 0.96 * pow(1.0 - ndv, 4.5);

            vec3 deep_col = srgb_to_linear(mix(water_colour * 0.50, vec3(0.03, 0.14, 0.28), 0.72));
            vec3 shallow_col = srgb_to_linear(vec3(0.12, 0.34, 0.48));
            vec3 sky_tint = srgb_to_linear(vec3(0.58, 0.68, 0.80));
            vec3 body = mix(deep_col, shallow_col, shallow * 0.65);
            vec3 col = mix(body, sky_tint * 0.52, fresnel * 0.55);
            col = mix(col, srgb_to_linear(vec3(0.86, 0.90, 0.96)), foam * 0.84);

            ALBEDO = col;
            METALLIC = mix(0.14, 0.0, foam);
            ROUGHNESS = mix(0.06, 0.55, foam);
            SPECULAR = mix(0.92, 0.35, foam);
            ALPHA = COLOR.a * mix(0.94, 0.72, shallow * (1.0 - foam));
        }
        """;

    private static Shader? _shader;
    private static Shader? _remasterShader;

    /// <summary>Drops the shared shaders at shutdown, so their wrappers are not finalized after the engine.</summary>
    internal static void ReleaseShared()
    {
        _shader?.Dispose();
        _shader = null;
        _remasterShader?.Dispose();
        _remasterShader = null;
    }

    /// <summary>
    /// CDXWater::Render's state for one render: the grid at (camera x, y, level), and the three matrices from the
    /// camera's position, its up column and the drift angle (WATER_ADVANCE's angle2).
    /// </summary>
    public static MeshInstance3D Build(TerrainTexture terrain, float level, TextureLibrary textures, FVector camPos,
        FMatrix camOri, float angle2, HaloRemaster? remaster = null)
    {
        string caustic = $@"mixers\caustic{terrain.WaterNumber:00}.tga";
        string reflection = $@"mixers\reflection{terrain.WaterNumber:00}.tga";
        using var st = new SurfaceTool();
        st.Begin(Mesh.PrimitiveType.Triangles);
        float x = GridStart;
        float y = GridStart;
        var verts = new (Vector3 Pos, Vector2 Uv, float Alpha)[GridSide * GridSide];
        int n = 0;
        for (int j = GridSide; j > 0; j--)
        {
            for (int i = GridSide; i > 0; i--)
            {
                int alpha = 500 - (int)((MathF.Sqrt((x * x) + (y * y)) * GridFade) * 500.0f);
                alpha = Math.Clamp(alpha, 0, 255);
                verts[n++] = (Host.ToGodot(new FVector(x + camPos.X, y + camPos.Y, level)), new Vector2(x, y), alpha / 255f);
                x += GridStep;
            }

            y += GridStep;
            x -= GridStep * GridSide;
        }

        void V(int i)
        {
            st.SetNormal(Vector3.Up);
            st.SetColor(new Color(1, 1, 1, verts[i].Alpha));
            st.SetUV(verts[i].Uv);
            st.AddVertex(verts[i].Pos);
        }

        for (int j = 0; j < GridSide - 1; j++)
        {
            for (int i = 0; i < GridSide - 1; i++)
            {
                int a = (j * GridSide) + i;
                V(a);
                V(a + GridSide);
                V(a + 1);
                V(a + 1);
                V(a + GridSide);
                V(a + GridSide + 1);
            }
        }

        (Vector2 o0, Vector2 o1, Vector2 o2) = Offsets(camPos, camOri, angle2);
        GD.Print($"HOST: water {terrain.WaterNumber:00} colour {terrain.WaterColour:x8} level {level}; angle2 {angle2}; "
            + $"texture0 offset {BitConverter.SingleToUInt32Bits(o0.X):x8} {BitConverter.SingleToUInt32Bits(o0.Y):x8}");

        static Vector3 Bytes(uint col, float scale) => new Vector3((col >> 16) & 255, (col >> 8) & 255, col & 255) * scale;
        ImageTexture causticTex = textures.Get(caustic) ?? textures.Find(caustic, 4) ?? throw new InvalidOperationException($"no texture {caustic}");
        ImageTexture reflectionTex = textures.Get(reflection) ?? textures.Find(reflection, 3) ?? throw new InvalidOperationException($"no texture {reflection}");
        _shader ??= new Shader { Code = Shader };
        // After the surf (CDXWater::Render draws SURF first, then the grid).
        var material = new ShaderMaterial { Shader = _shader, RenderPriority = 1 };
        material.SetShaderParameter("caustic", causticTex);
        material.SetShaderParameter("reflection", reflectionTex);
        material.SetShaderParameter("water_colour", Bytes(terrain.WaterColour, 1 / 255f));
        material.SetShaderParameter("m0", new Vector4(0.1f, 0.03f, 0.03f, -0.1f));
        material.SetShaderParameter("o0", o0);
        material.SetShaderParameter("m1", new Vector4(0.03f, 0.1f, 0.1f, -0.03f));
        material.SetShaderParameter("o1", o1);
        material.SetShaderParameter("m2", new Vector4(1.0f / 256, 0, 0, 1.0f / 256));
        material.SetShaderParameter("o2", o2);
        material.SetShaderParameter("fog_colour", Bytes(terrain.Fog, 1 / 255f));
        material.SetShaderParameter("fog_density", terrain.FogDensity);
        var mesh = new ArrayMesh();
        using Godot.Collections.Array arrays = st.CommitToArrays();
        mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
        mesh.SurfaceSetMaterial(0, material);
        ShaderMaterial? rmat = null;
        if (remaster is not null)
        {
            _remasterShader ??= new Shader { Code = RemasterShader };
            rmat = new ShaderMaterial { Shader = _remasterShader, RenderPriority = 1 };
            rmat.SetShaderParameter("caustic", causticTex);
            rmat.SetShaderParameter("reflection", reflectionTex);
            rmat.SetShaderParameter("water_colour", Bytes(terrain.WaterColour, 1 / 255f));
            rmat.SetShaderParameter("water_phase", angle2);
            remaster.OwnResource(rmat);
            remaster.RegisterSurface(mesh, 0, material, rmat);
        }

        return new MeshInstance3D { Mesh = mesh, CastShadow = GeometryInstance3D.ShadowCastingSetting.Off, Name = "Water" };
    }

    private static (MeshInstance3D Node, ShaderMaterial ClassicMaterial, ShaderMaterial? RemasterMaterial) BuildWithMaterials(
        TerrainTexture terrain, float level, TextureLibrary textures, FVector camPos, FMatrix camOri, float angle2,
        HaloRemaster? remaster)
    {
        MeshInstance3D node = Build(terrain, level, textures, camPos, camOri, angle2, remaster);
        var mesh = (ArrayMesh)node.Mesh!;
        // Capture both materials explicitly so Classic is owned/disposed and kept in sync even when starting in Remastered mode.
        ShaderMaterial classicMat;
        ShaderMaterial? remasterMat = null;
        if (remaster is not null && remaster.TryGetSurfaceMaterials(mesh, 0, out Material? c, out Material? r))
        {
            classicMat = (ShaderMaterial)c!;
            remasterMat = r as ShaderMaterial;
        }
        else
        {
            classicMat = (ShaderMaterial)mesh.SurfaceGetMaterial(0);
        }
        return (node, classicMat, remasterMat);
    }

    /// <summary>One camera-centred grid; only its placement and shader offsets change during live play.</summary>
    public static LiveView CreateLive(TerrainTexture terrain, float level, TextureLibrary textures, FVector camPos,
        FMatrix camOri, float angle2, HaloRemaster? remaster = null)
    {
        // Bake the fixed level and local grid once. Snapshot Build continues to bake world positions exactly as before.
        (MeshInstance3D node, ShaderMaterial classicMat, ShaderMaterial? remasterMat) =
            BuildWithMaterials(terrain, level, textures, new FVector(0, 0, 0), camOri, angle2, remaster);
        var live = new LiveView(node, classicMat, remasterMat);
        live.Update(camPos, camOri, angle2);
        return live;
    }

    public sealed class LiveView : IDisposable
    {
        private readonly ArrayMesh _mesh;
        private readonly ShaderMaterial _classicMaterial;
        private readonly ShaderMaterial? _remasterMaterial;
        private bool _disposed;

        internal LiveView(MeshInstance3D node, ShaderMaterial classicMaterial, ShaderMaterial? remasterMaterial)
        {
            Node = node;
            _mesh = (ArrayMesh)node.Mesh!;
            _classicMaterial = classicMaterial;
            _remasterMaterial = remasterMaterial;
        }

        public MeshInstance3D Node { get; }

        public void Update(FVector camPos, FMatrix camOri, float angle2)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Node.Position = Host.ToGodot(new FVector(camPos.X, camPos.Y, 0));
            (Vector2 o0, Vector2 o1, Vector2 o2) = Offsets(camPos, camOri, angle2);
            if (GodotObject.IsInstanceValid(_classicMaterial))
            {
                _classicMaterial.SetShaderParameter("o0", o0);
                _classicMaterial.SetShaderParameter("o1", o1);
                _classicMaterial.SetShaderParameter("o2", o2);
            }
            if (_remasterMaterial is not null && GodotObject.IsInstanceValid(_remasterMaterial))
            {
                _remasterMaterial.SetShaderParameter("water_phase", angle2);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (GodotObject.IsInstanceValid(Node))
            {
                Node.GetParent()?.RemoveChild(Node);
                Node.Free();
            }

            _mesh.SurfaceSetMaterial(0, null);
            _mesh.Dispose();
            // Remaster material is owned and disposed by HaloRemaster; LiveView owns Classic material.
            if (GodotObject.IsInstanceValid(_classicMaterial)) _classicMaterial.Dispose();
        }
    }

    private static (Vector2 O0, Vector2 O1, Vector2 O2) Offsets(FVector camPos, FMatrix camOri, float angle2)
    {
        // The matrices, as CDXWater::Render sets them for the grid (cx, cy the camera's position; up its Y column).
        float cx = camPos.X;
        float cy = camPos.Y;
        var up = new FVector(camOri.Row0.Y, camOri.Row1.Y, camOri.Row2.Y);
        float s = (float)Math.Sin(angle2);
        float c = (float)Math.Cos(angle2);
        float a2 = angle2 + Pi;
        float s2 = (float)Math.Sin(a2);
        float c2 = (float)Math.Cos(a2);
        var o0 = new Vector2(((s + cx) * 0.1f) + (cy * 0.03f), (c * 0.1f) - (cy * 0.1f) + (cx * 0.03f));
        var o1 = new Vector2(((s2 + cy) * 0.1f) + (cx * 0.03f), ((c2 + cx) * 0.1f) - (cy * 0.03f));
        var o2 = new Vector2((up.X * 0.02f) - (camPos.X * 0.0015f) + (cx * (1.0f / 256)),
            (up.Y * 0.02f) - (camPos.Y * 0.0015f) + (cy * (1.0f / 256)));
        return (o0, o1, o2);
    }

    /// <summary>WATER_ADVANCE for angle2: += the render frame length × 0.05, wrapped at 2π (viewpoint 0 only).</summary>
    public static float Advance(float angle, float frameLength)
    {
        angle += frameLength * 0.05f;
        if (angle > Pi * 2)
        {
            angle -= Pi * 2;
        }

        return angle;
    }
}
