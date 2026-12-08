// SPDX-License-Identifier: GPL-3.0-only
// 1-frame Classic <-> Remastered Forward+ Vulkan renderer controller for OnslaughtRebuild.Host.

using System.Diagnostics;
using Godot;
using OnslaughtRebuild.Host.Landscape;
using OnslaughtRebuild.Parity.Maths;

namespace OnslaughtRebuild.Host;

public sealed class HaloRemaster : IDisposable
{
    public const string SrgbHelper = """
        vec3 srgb_to_linear(vec3 c) {
            vec3 cl = clamp(c, 0.0, 1.0);
            vec3 lo = cl / 12.92;
            vec3 hi = pow((cl + 0.055) / 1.055, vec3(2.4));
            return mix(lo, hi, step(vec3(0.04045), cl));
        }
        """;

    private readonly List<(MeshInstance3D Node, Material Classic, Material Remaster)> _overrides = [];
    private readonly List<(ArrayMesh Mesh, int Surface, Material Classic, Material Remaster)> _surfaces = [];
    private readonly HashSet<(ulong ClassicId, ulong RemasterId)> _uniqueMaterialPairs = [];
    private readonly List<Action<bool>> _customSwitchers = [];
    private readonly List<GodotObject> _ownedResources = [];

    private SubViewport? _viewport;
    private WorldEnvironment? _worldEnv;
    private Godot.Environment? _classicEnv;
    private Godot.Environment? _remasterEnv;
    private DirectionalLight3D? _sunLight;
    private DirectionalLight3D? _antiSunLight;
    private DirectionalLight3D? _snowBounceLight;
    private bool _disposed;

    public bool IsRemastered { get; private set; }
    public double LastSwitchMs { get; private set; }

    /// <summary>Number of unique (classic, remaster) material pairs currently registered.</summary>
    public int UniqueMaterials => _uniqueMaterialPairs.Count;

    /// <summary>Total surface/override bindings swapped on F1 toggle.</summary>
    public int RegisteredMaterials => _overrides.Count + _surfaces.Count;

    public HaloRemaster(bool startRemastered)
    {
        IsRemastered = startRemastered;
    }

    public static bool InitialModeFromEnv(bool defaultRemastered)
    {
        string? raw = System.Environment.GetEnvironmentVariable("HALO_REMASTER");
        return raw switch
        {
            "1" or "true" or "TRUE" => true,
            "0" or "false" or "FALSE" => false,
            _ => defaultRemastered,
        };
    }

    public void AttachViewport(SubViewport view)
    {
        _viewport = view;
        ConfigureViewport(view, IsRemastered);
    }

    public static void ConfigureViewport(SubViewport view, bool remastered = true)
    {
        view.Msaa3D = remastered ? Viewport.Msaa.Msaa4X : Viewport.Msaa.Disabled;
        view.AnisotropicFilteringLevel = remastered
            ? Viewport.AnisotropicFiltering.Anisotropy8X
            : Viewport.AnisotropicFiltering.Disabled;
        view.PositionalShadowAtlasSize = remastered ? 4096 : 0;
        view.UseHdr2D = false;
    }

    public static Vector3 SunLightDirection(TerrainTexture terrain)
    {
        (float sx, float sy, float sz) = terrain.SunPos;
        Vector3 lightDir = Host.ToGodot(new FVector(-sx, -sy, -sz)).Normalized();
        if (System.Environment.GetEnvironmentVariable("HOST_FLIP_SUN") == "1")
        {
            lightDir = -lightDir;
        }

        return lightDir;
    }

    public void OwnResource(GodotObject res) => _ownedResources.Add(res);

    public void RegisterOverride(MeshInstance3D node, Material classic, Material remaster)
    {
        _overrides.Add((node, classic, remaster));
        _uniqueMaterialPairs.Add((classic.GetInstanceId(), remaster.GetInstanceId()));
        node.MaterialOverride = IsRemastered ? remaster : classic;
    }

    public void RegisterSurface(ArrayMesh mesh, int surface, Material classic, Material remaster)
    {
        _surfaces.Add((mesh, surface, classic, remaster));
        _uniqueMaterialPairs.Add((classic.GetInstanceId(), remaster.GetInstanceId()));
        mesh.SurfaceSetMaterial(surface, IsRemastered ? remaster : classic);
    }

    public void RegisterMaterialPair(Material classic, Material remaster)
    {
        _uniqueMaterialPairs.Add((classic.GetInstanceId(), remaster.GetInstanceId()));
    }

    public void RegisterCustom(Action<bool> switcher)
    {
        _customSwitchers.Add(switcher);
        switcher(IsRemastered);
    }

    public bool TryGetSurfaceMaterials(ArrayMesh mesh, int surface, out Material? classic, out Material? remastered)
    {
        for (int i = _surfaces.Count - 1; i >= 0; i--)
        {
            var b = _surfaces[i];
            if (ReferenceEquals(b.Mesh, mesh) && b.Surface == surface)
            {
                classic = b.Classic;
                remastered = b.Remaster;
                return true;
            }
        }
        classic = null;
        remastered = null;
        return false;
    }

    private static Basis SafeLookingAt(Vector3 dir)
    {
        Vector3 up = Mathf.Abs(dir.Dot(Vector3.Up)) > 0.99f ? Vector3.Forward : Vector3.Up;
        return Basis.LookingAt(dir, up);
    }

    public void AttachWorld(Node3D world, TerrainTexture terrain)
    {
        Vector3 lightDir = SunLightDirection(terrain);

        // Warm golden-hour directional sun aligned to retail Level 100's SunPos, with 4-split PSSM cascaded shadows.
        _sunLight = new DirectionalLight3D
        {
            Name = "RemasterSunLight",
            Basis = SafeLookingAt(lightDir),
            LightColor = new Color(1.0f, 0.88f, 0.68f),
            LightEnergy = 1.85f,
            LightIndirectEnergy = 1.05f,
            LightVolumetricFogEnergy = 0.90f,
            LightSpecular = 1.0f,
            ShadowEnabled = true,
            DirectionalShadowMode = DirectionalLight3D.ShadowMode.Parallel4Splits,
            DirectionalShadowMaxDistance = 420.0f,
            DirectionalShadowBlendSplits = true,
            DirectionalShadowSplit1 = 0.05f,
            DirectionalShadowSplit2 = 0.16f,
            DirectionalShadowSplit3 = 0.42f,
            ShadowBias = 0.025f,
            ShadowNormalBias = 1.05f,
            ShadowBlur = 1.05f,
            ShadowOpacity = 0.86f,
            Visible = IsRemastered,
        };
        world.AddChild(_sunLight);

        // Cool arctic twilight fill opposite the sun so backlit units and structures keep crisp cobalt/blue legibility.
        Vector3 antiDir = new Vector3(-lightDir.X, -0.35f, -lightDir.Z).Normalized();
        _antiSunLight = new DirectionalLight3D
        {
            Name = "RemasterAntiSunFill",
            Basis = SafeLookingAt(antiDir),
            LightColor = new Color(0.52f, 0.68f, 1.0f),
            LightEnergy = 0.42f,
            LightIndirectEnergy = 0.58f,
            LightVolumetricFogEnergy = 0.0f,
            LightSpecular = 0.32f,
            ShadowEnabled = false,
            Visible = IsRemastered,
        };
        world.AddChild(_antiSunLight);

        // Soft upward arctic snow-bounce GI fill: illuminates undersides and backlit legs/carapace of the Aquila
        // and structures without washing out upward-facing sunlit terrain (N·L <= 0 on flat snow).
        Vector3 bounceDir = new Vector3(-lightDir.X * 0.25f, 0.94f, -lightDir.Z * 0.25f).Normalized();
        _snowBounceLight = new DirectionalLight3D
        {
            Name = "RemasterSnowBounceFill",
            Basis = Basis.LookingAt(bounceDir, Vector3.Forward),
            LightColor = new Color(0.72f, 0.82f, 0.96f),
            LightEnergy = 0.18f,
            LightIndirectEnergy = 0.30f,
            LightVolumetricFogEnergy = 0.0f,
            LightSpecular = 0.12f,
            ShadowEnabled = false,
            Visible = IsRemastered,
        };
        world.AddChild(_snowBounceLight);

        // Classic environment: Linear tonemap under Forward+ (note: MSAA/AF and linear-space blending still apply in Forward+).
        _classicEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color,
            BackgroundColor = Colors.Black,
            TonemapMode = Godot.Environment.ToneMapper.Linear,
            TonemapExposure = 1.0f,
            FogEnabled = false,
            VolumetricFogEnabled = false,
            SsaoEnabled = false,
            GlowEnabled = false,
        };

        // Remastered environment: Golden-sunset-over-arctic-snow Sky IBL (bright snow ground bounce + cool twilight sky)
        // + ACES Filmic + subtle Volumetric Fog + balanced SSAO + Glow.
        var skyMat = new ProceduralSkyMaterial
        {
            SkyTopColor = new Color(0.21f, 0.33f, 0.62f),
            SkyHorizonColor = new Color(0.75f, 0.62f, 0.55f),
            SkyCurve = 0.20f,
            SkyEnergyMultiplier = 1.02f,
            GroundBottomColor = new Color(0.26f, 0.32f, 0.44f),
            GroundHorizonColor = new Color(0.50f, 0.54f, 0.68f),
            GroundCurve = 0.09f,
            GroundEnergyMultiplier = 0.90f,
            SunAngleMax = 24.0f,
            SunCurve = 0.14f,
        };
        var sky = new Sky { SkyMaterial = skyMat, RadianceSize = Sky.RadianceSizeEnum.Size256 };
        _ownedResources.Add(skyMat);
        _ownedResources.Add(sky);

        uint fog = terrain.Fog;
        var fogColor = new Color(((fog >> 16) & 255) / 255f, ((fog >> 8) & 255) / 255f, (fog & 255) / 255f);

        _remasterEnv = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Sky,
            Sky = sky,
            AmbientLightSource = Godot.Environment.AmbientSource.Sky,
            AmbientLightSkyContribution = 0.80f,
            AmbientLightColor = new Color(0.36f, 0.46f, 0.70f),
            AmbientLightEnergy = 0.64f,
            ReflectedLightSource = Godot.Environment.ReflectionSource.Sky,

            TonemapMode = Godot.Environment.ToneMapper.Aces,
            TonemapExposure = 0.98f,
            TonemapWhite = 6.0f,

            VolumetricFogEnabled = true,
            VolumetricFogDensity = 0.0018f,
            VolumetricFogAlbedo = new Color(0.84f, 0.80f, 0.92f),
            VolumetricFogEmission = new Color(0.16f, 0.13f, 0.18f),
            VolumetricFogEmissionEnergy = 0.02f,
            VolumetricFogAnisotropy = 0.56f,
            VolumetricFogLength = 400.0f,
            VolumetricFogDetailSpread = 2.0f,
            VolumetricFogAmbientInject = 0.10f,
            VolumetricFogTemporalReprojectionEnabled = true,

            FogEnabled = true,
            FogMode = Godot.Environment.FogModeEnum.Exponential,
            FogLightColor = fogColor.Lerp(new Color(0.86f, 0.76f, 0.78f), 0.22f),
            FogLightEnergy = 0.58f,
            FogDensity = 0.00055f,
            FogAerialPerspective = 0.45f,
            FogSkyAffect = 0.0f,

            SsaoEnabled = true,
            SsaoRadius = 1.55f,
            SsaoIntensity = 1.55f,
            SsaoPower = 1.40f,
            SsaoDetail = 0.52f,
            SsaoHorizon = 0.06f,
            SsaoSharpness = 0.95f,

            GlowEnabled = true,
            GlowNormalized = true,
            GlowIntensity = 0.36f,
            GlowStrength = 0.68f,
            GlowBloom = 0.06f,
            GlowHdrThreshold = 1.25f,
            GlowBlendMode = Godot.Environment.GlowBlendModeEnum.Additive,

            AdjustmentEnabled = true,
            AdjustmentBrightness = 1.0f,
            AdjustmentContrast = 1.06f,
            AdjustmentSaturation = 1.12f,
        };

        _worldEnv = new WorldEnvironment
        {
            Name = "HaloWorldEnvironment",
            Environment = IsRemastered ? _remasterEnv : _classicEnv,
        };
        world.AddChild(_worldEnv);
    }

    public double Apply(bool remastered)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        long start = Stopwatch.GetTimestamp();
        IsRemastered = remastered;

        if (_viewport is not null && GodotObject.IsInstanceValid(_viewport))
        {
            ConfigureViewport(_viewport, remastered);
        }

        if (_worldEnv is not null && GodotObject.IsInstanceValid(_worldEnv))
        {
            _worldEnv.Environment = remastered ? _remasterEnv : _classicEnv;
        }

        if (_sunLight is not null && GodotObject.IsInstanceValid(_sunLight))
        {
            _sunLight.Visible = remastered;
        }

        if (_antiSunLight is not null && GodotObject.IsInstanceValid(_antiSunLight))
        {
            _antiSunLight.Visible = remastered;
        }

        if (_snowBounceLight is not null && GodotObject.IsInstanceValid(_snowBounceLight))
        {
            _snowBounceLight.Visible = remastered;
        }

        for (int i = _overrides.Count - 1; i >= 0; i--)
        {
            (MeshInstance3D node, Material classic, Material remaster) = _overrides[i];
            if (!GodotObject.IsInstanceValid(node))
            {
                _overrides.RemoveAt(i);
                continue;
            }

            node.MaterialOverride = remastered ? remaster : classic;
        }

        for (int i = _surfaces.Count - 1; i >= 0; i--)
        {
            (ArrayMesh mesh, int surface, Material classic, Material remaster) = _surfaces[i];
            if (!GodotObject.IsInstanceValid(mesh))
            {
                _surfaces.RemoveAt(i);
                continue;
            }

            mesh.SurfaceSetMaterial(surface, remastered ? remaster : classic);
        }

        foreach (Action<bool> switcher in _customSwitchers)
        {
            switcher(remastered);
        }

        LastSwitchMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        return LastSwitchMs;
    }

    public double Toggle() => Apply(!IsRemastered);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _overrides.Clear();
        _surfaces.Clear();
        _uniqueMaterialPairs.Clear();
        _customSwitchers.Clear();

        if (_worldEnv is not null && GodotObject.IsInstanceValid(_worldEnv))
        {
            _worldEnv.Environment = null;
        }

        _classicEnv?.Dispose();
        _remasterEnv?.Dispose();
        _classicEnv = null;
        _remasterEnv = null;

        for (int i = _ownedResources.Count - 1; i >= 0; i--)
        {
            GodotObject res = _ownedResources[i];
            if (GodotObject.IsInstanceValid(res))
            {
                res.Dispose();
            }
        }

        _ownedResources.Clear();
        _viewport = null;
        _worldEnv = null;
        _sunLight = null;
        _antiSunLight = null;
        _snowBounceLight = null;
    }
}
