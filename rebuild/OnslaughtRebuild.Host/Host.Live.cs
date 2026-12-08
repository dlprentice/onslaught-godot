// SPDX-License-Identifier: GPL-3.0-only

using Godot;
using OnslaughtRebuild.Parity.Clock;
using OnslaughtRebuild.Parity.Data;
using OnslaughtRebuild.Parity.Game;
using OnslaughtRebuild.Parity.Maths;
using OnslaughtRebuild.Parity.Things;

namespace OnslaughtRebuild.Host;

public partial class Host
{
    private bool _liveMode;
    private bool _liveDraw;
    private LiveHostTrace? _liveTrace;
    private LevelSession? _liveSession;
    private GameFiles? _liveFiles;
    private TextureLibrary? _liveTextures;
    private HostInputAdapter? _liveInput;
    private Window? _liveWindow;
    private Node3D? _liveWorld;
    private Camera3D? _liveCamera;
    private HudTargetState _hudTargets = new();
    private TargetBoxView? _targetBox;
    private Node3D? _liveSky;
    private TerrainLiveView? _liveTerrain;
    private MeshView? _liveMeshView;
    private MeshView.LiveSet? _liveMeshes;
    private WaterView.LiveView? _liveWater;
    private SurfView.LiveView? _liveSurf;
    private HudView.TextureCache? _liveHudTextures;
    private TransientHostView? _liveHud;
    private TransientHostView? _liveBattleLine;
    private TransientHostView? _liveParticles;
    private TextureRect? _liveImage;
    private Label? _liveBanner;
    private Label? _liveNotice;
    private bool _liveReplay;
    private bool _liveFocused;
    private bool _liveOwnsMouse;
    private bool _liveDisposed;
    private bool _liveFinished;
    private bool _liveFailure;
    private bool _liveAudioEnabled;
    private LiveSoundSources? _liveSoundSources;
    private LiveSoundDevice? _liveSoundDevice;
    private GodotSoundPlayers? _liveSoundPlayers;
    private LiveAudioOutputStartup? _liveAudioStartup;
    private string? _liveStop;
    private long? _liveEndPresent;
    private double _liveAccumulator;
    private double _liveDiscardedSeconds;
    private Input.MouseModeEnum _livePreviousMouseMode;
    private int _liveStartUniqueMaterials = -1;
    private int _liveStartSurfaces = -1;
    private int _livePerfWarmupFrames;
    private int _livePerfFrames;
    private double _livePerfMsSum;
    private double _livePerfMsMax;
    private int _livePerfPresents;
    private int _liveHudPresents;

    /// <summary>
    /// Opt-in Level 100 presentation, not the front-end/career route. The same parity session owns input, rendering
    /// callbacks and simulation. Godot paces fixed Presents; it never supplies a variable simulation delta.
    /// HOST_TAPE is a replay viewer and never mixes physical input with its recorded events. HOST_END_PRESENT
    /// optionally bounds a run and takes HOST_CAPTURE at that final state after four host render frames.
    /// </summary>
    private void ReadyLive()
    {
        if (_liveMode) throw new InvalidOperationException("Live startup was already requested.");
        _liveMode = true;
        _liveDraw = System.Environment.GetEnvironmentVariable("HOST_DRAW") != "0";
        _capture = HostStart.OutputFile("HOST_CAPTURE");
        if (!_liveDraw && _capture is not null)
        {
            throw new ArgumentException("HOST_CAPTURE requires drawing; remove HOST_DRAW=0");
        }

        string? tape = HostStart.Tape();
        _liveReplay = tape is not null;
        if (!_liveDraw && !_liveReplay)
        {
            throw new ArgumentException("HOST_DRAW=0 requires HOST_TAPE; physical input requires the visible preview");
        }

        int present = int.TryParse(System.Environment.GetEnvironmentVariable("HOST_PRESENT"), out int n) ? Math.Max(n, 3) : 3;
        if (long.TryParse(System.Environment.GetEnvironmentVariable("HOST_END_PRESENT"), out long end) && end >= present)
        {
            _liveEndPresent = end;
        }
        else if (System.Environment.GetEnvironmentVariable("HOST_END_PRESENT") is not null)
        {
            throw new ArgumentException("HOST_END_PRESENT must be at least the initial HOST_PRESENT (default 3)");
        }

        _liveAudioEnabled = System.Environment.GetEnvironmentVariable("HOST_AUDIO") == "1";
        if (_liveAudioEnabled && System.Environment.GetEnvironmentVariable("HOST_AUDIO_OUTPUT_DEVICE") is { } outputDevice)
        {
            if (_liveReplay) throw new ArgumentException("HOST_AUDIO=1 is ordinary live playback; measured tapes keep their virtual device.");
            string manifest = System.Environment.GetEnvironmentVariable("ONSLAUGHT_VOICE_PCM")
                ?? throw new ArgumentException("HOST_AUDIO=1 requires ONSLAUGHT_VOICE_PCM (the prepared voice manifest).");
            _liveAudioStartup = new LiveAudioOutputStartup(outputDevice,
                AudioServer.GetDriverName, AudioServer.GetOutputDeviceList, () => AudioServer.OutputDevice,
                device => AudioServer.OutputDevice = device, Time.GetTicksMsec,
                () => CompleteReadyLive(present, tape, manifest, outputDevice));
            GD.Print("HOST_AUDIO_OUTPUT_PENDING logical_acknowledgement_only=true");
            return;
        }

        CompleteReadyLive(present, tape, null, null);
    }

    private void CompleteReadyLive(int present, string? tape, string? voiceManifest, string? outputDevice)
    {
        _liveFiles = GameFiles.Require();
        _liveTextures = new TextureLibrary(_liveFiles.Read);
        var surf = new SurfView();
        if (_liveAudioEnabled)
        {
            if (_liveReplay) throw new ArgumentException("HOST_AUDIO=1 is ordinary live playback; measured tapes keep their virtual device.");
            string manifest = voiceManifest ?? System.Environment.GetEnvironmentVariable("ONSLAUGHT_VOICE_PCM")
                ?? throw new ArgumentException("HOST_AUDIO=1 requires ONSLAUGHT_VOICE_PCM (the prepared voice manifest).");
            var voices = new VoicePcmLibrary(manifest, _liveFiles.Read);
            _liveSoundPlayers = new GodotSoundPlayers(this, outputDevice);
            _liveSoundDevice = new LiveSoundDevice(sample => _liveSoundSources!.Pcm(sample), _liveSoundPlayers.Create);
            _liveSession = LevelSession.Load(100, _liveFiles.Read, _ => new PcmMessageVoice(voices, () => _liveSoundSources!),
                (tag, c) => _liveTextures.ReadChunk(tag, c) || surf.ReadChunk(tag, c),
                soundDeviceOptions: options =>
                {
                    _liveSoundSources = new LiveSoundSources(_liveFiles.Read(@"data\sounds\sounds_english_pc.xap").Bytes, options);
                    return _liveSoundSources.Options(_liveSoundDevice);
                });
        }
        else
        {
            // The existing silent reference viewer keeps its virtual voice/clock unchanged.
            _liveSession = LevelSession.Load(100, _liveFiles.Read, LevelSession.VirtualVoiceFor(_liveFiles.Read),
                (tag, c) => _liveTextures.ReadChunk(tag, c) || surf.ReadChunk(tag, c));
        }
        if (tape is not null)
        {
            _liveSession.Tape = OnslaughtRebuild.Parity.RetailTape.Load(tape);
        }

        if (HostStart.OutputFile("HOST_TRACE") is { } trace)
        {
            _liveTrace = new LiveHostTrace(trace, _liveDraw, _liveReplay, silentVirtualVoice: !_liveAudioEnabled);
        }

        while (_liveSession.PresentCount < present && !_liveSession.Ended && _liveStop is null)
        {
            AdvanceLiveCore();
            if (_liveSession.PresentCount < present)
            {
                _liveTrace?.Write(_liveSession);
            }
        }

        if (_liveDraw)
        {
            BuildLiveScene(surf);
        }

        _liveWindow = GetWindow();
        _liveWindow.FocusEntered += LiveFocusEntered;
        _liveWindow.FocusExited += LiveFocusExited;
        _liveFocused = _liveWindow.HasFocus();
        _liveSoundDevice?.SetSuspended(!_liveFocused);
        if (!_liveReplay)
        {
            // Even focus-release adapters mutate held/queued platform input. Replay therefore has no adapter,
            // so losing window focus cannot clear keys or relative motion delivered by the tape.
            _liveInput = new HostInputAdapter(_liveSession.Input.Input, _liveSession.Input.Mouse);
            _liveInput.SetFocused(_liveFocused);
        }
        UpdateLivePresentation();
        _liveTrace?.Write(_liveSession);
        CheckLiveEnd();
        UpdateLiveNotice();
        GD.Print($"HOST_LIVE_READY level=100 present={_liveSession.PresentCount} replay={_liveReplay} silent={!_liveAudioEnabled} focused={_liveFocused} drawing={_liveDraw}");
        if (_liveAudioEnabled) GD.Print("HOST_AUDIO_POLICY pool=host-empty-256 channels=12 continuous-rate=true spatial=godot waveform-equivalence=false");
    }

    private void BuildLiveScene(SurfView surf)
    {
        _hudTargets = new HudTargetState();
        LevelSession session = _liveSession!;
        TextureLibrary textures = _liveTextures!;
        if (System.Environment.GetEnvironmentVariable("HALO_BENCH_UNCAP") == "1")
        {
            DisplayServer.WindowSetVsyncMode(DisplayServer.VSyncMode.Disabled);
        }

        Vector2I vpSize = ConfiguredViewportSize(1280, 720);
        _view = new SubViewport { Size = vpSize, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        HaloRemaster.ConfigureViewport(_view);
        AddChild(_view);
        _liveWorld = new Node3D { Name = "LevelWorld" };
        _view.AddChild(_liveWorld);
        var chunk = new ChunkReader(session.Resources.OpenAt(session.Resources.EngineResourcesPosition));
        Landscape.TerrainTexture terrain = Landscape.TerrainTexture.Read(chunk);
        _remaster = new HaloRemaster(HaloRemaster.InitialModeFromEnv(defaultRemastered: true));
        _remaster.AttachWorld(_liveWorld, terrain);
        int[] levels = TerrainView.ChooseLevels(session.Context.Map, _landscapeView);
        _liveTerrain = TerrainView.BuildLive(session.Context.Map, terrain, textures, levels, new Vector2(_cloudU, _cloudV), _remaster);
        _liveWorld.AddChild(_liveTerrain.Root);
        _liveCamera = new Camera3D { KeepAspect = Camera3D.KeepAspectEnum.Width, Near = 0.1f, Far = 20000 };
        _liveWorld.AddChild(_liveCamera);
        _liveMeshView = new MeshView(textures, terrain, _remaster);
        _liveMeshView.PrewarmMaterials(session);
        _liveMeshes = _liveMeshView.CreateLive(_liveWorld);
        Texture2D? white = textures.Get(@"hud\v2\white.tga") ?? textures.Find(@"hud\v2\white.tga", 0);
        _targetBox = new TargetBoxView(_liveMeshView, this, white is null ? new Vector2I(64, 64) : (Vector2I)white.GetSize());
        _liveHudTextures = new HudView.TextureCache();
        if (session.Game.GetCurrentCamera(0) is { } camera)
        {
            (FVector pos, FMatrix ori, _) = Interpolated(camera, session.Game.Loop.Fraction2);
            _liveSky = SkyView.Build(terrain.KempyCube, textures, pos, _remaster);
            _liveWorld.AddChild(_liveSky);
            _liveSurf = surf.CreateLive(terrain, textures, pos, ori, _waterAngle, _waterScroll, _remaster);
            if (_liveSurf is not null)
            {
                _liveWorld.AddChild(_liveSurf.Node);
            }

            if (System.Environment.GetEnvironmentVariable("HOST_NO_GRID") != "1")
            {
                _liveWater = WaterView.CreateLive(terrain, session.Context.Map.WaterLevel, textures, pos, ori, _waterAngle, _remaster);
                _liveWorld.AddChild(_liveWater.Node);
            }
        }

        _liveImage = new TextureRect
        {
            Name = "LevelImage",
            Texture = _view.GetTexture(),
            Position = Vector2.Zero,
            Size = new Vector2(vpSize.X, vpSize.Y),
            MouseFilter = Control.MouseFilterEnum.Ignore,
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        };
        _liveImage.SetAnchorsPreset(Control.LayoutPreset.FullRect);
        AddChild(_liveImage);
        if (_flowMode)
        {
            // The whole-game host shows its own status; the live preview's banner and notice are not made.
            return;
        }

        _liveBanner = new Label
        {
            Name = "PreviewStatus",
            Position = new Vector2(8, 6),
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _liveBanner.AddThemeColorOverride("font_shadow_color", Colors.Black);
        _liveBanner.AddThemeConstantOverride("shadow_offset_x", 1);
        _liveBanner.AddThemeConstantOverride("shadow_offset_y", 1);
        AddChild(_liveBanner);
        _liveNotice = new Label
        {
            Name = "PreviewNotice",
            Position = new Vector2(Mathf.Max(32, (vpSize.X - 576) * 0.5f), Mathf.Max(32, (vpSize.Y - 120) * 0.5f)),
            Size = new Vector2(576, 120),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            AutowrapMode = TextServer.AutowrapMode.WordSmart,
            MouseFilter = Control.MouseFilterEnum.Ignore,
        };
        _liveNotice.AddThemeStyleboxOverride("normal", new StyleBoxFlat { BgColor = new Color(0, 0, 0, 0.85f) });
        AddChild(_liveNotice);

    }

    public override void _Input(InputEvent @event)
    {
        if (_hostReleased)
        {
            return;
        }

        if (_remaster is not null && @event is InputEventKey { Pressed: true, Echo: false, Keycode: Key.F1 })
        {
            double switchMs = _remaster.Toggle();
            double fps = Engine.GetFramesPerSecond();
            GD.Print($"HALO_TOGGLE mode={(_remaster.IsRemastered ? "remaster" : "classic")} switch_ms={switchMs:F3} fps={fps:F1} unique_materials={_remaster.UniqueMaterials} surfaces={_remaster.RegisteredMaterials}");
            UpdateLiveNotice();
            UpdateHaloStatusLabel();
            GetViewport().SetInputAsHandled();
            return;
        }

        if (_flowMode)
        {
            InputFlow(@event);
            return;
        }

        if (_liveMode && !_liveReplay && _liveStop is null && _liveFocused && _liveInput is { } adapter
            && _liveSession is { } session)
        {
            adapter.ClientWindowSize = GetViewport().GetVisibleRect().Size;
            if (adapter.Observe(@event, menuNavigationEnabled: !session.Game.Paused))
            {
                GetViewport().SetInputAsHandled();
            }
        }
    }

    private void LiveFocusEntered()
    {
        if (LiveTerminal) return;
        try
        {
            _liveSoundDevice?.SetSuspended(false);
            _liveFocused = true;
            _liveAccumulator = 0;
            _liveInput?.SetFocused(!_liveReplay);
            UpdateLiveNotice();
        }
        catch (Exception error) { FailLive(error); }
    }

    private void LiveFocusExited()
    {
        if (LiveTerminal) return;
        try
        {
            _liveSoundDevice?.SetSuspended(true);
            _liveFocused = false;
            _liveAccumulator = 0;
            _liveInput?.SetFocused(false);
            UpdateLiveNotice();
        }
        catch (Exception error) { FailLive(error); }
    }

    // Focus signals arrive outside _Process's exception boundary. A fault is terminal even if a later signal fires.
    private bool LiveTerminal => _liveDisposed || _liveFailure || _liveStop is not null;
    private bool CanAdvanceLive => !LiveTerminal && (_liveReplay || _liveFocused);

    private void ProcessLive(double delta)
    {
        // There is deliberately no session, input adapter, trace or core clock to advance while this is pending.
        // Pump before the null-session return, then discard this host frame's delta even when startup completes.
        if (_liveAudioStartup is not null || TakeExitFault("audio-start"))
        {
            try
            {
                LiveAudioOutputStartup startup = _liveAudioStartup ?? throw ExitFaultError("audio-start");
                if (LiveTerminal) startup.Cancel();
                else startup.Pump(delta);
                if (!startup.Pending) _liveAudioStartup = null;
            }
            catch (Exception error)
            {
                GD.PrintErr(HostStart.FailureLine(error));
                FailLive(error);
                QuitHost(1);
            }
            return;
        }

        if (_liveSession is null || _liveDisposed)
        {
            return;
        }

        if (CanAdvanceLive)
        {
            if (++_livePerfWarmupFrames > 6)
            {
                double frameMs = delta * 1000.0;
                _livePerfMsSum += frameMs;
                if (frameMs > _livePerfMsMax) _livePerfMsMax = frameMs;
                _livePerfFrames++;
            }

            // Bound catch-up work. If rendering cannot keep pace the preview runs slower; core time still advances
            // by exactly ReplayDt per Present. Never fast-forward through time while unfocused.
            double accepted = Math.Clamp(delta, 0, PlatformClock.ReplayDt * 4);
            _liveDiscardedSeconds += Math.Max(0, delta - accepted);
            _liveAccumulator += accepted;
            int steps = 0;
            while (_liveAccumulator >= PlatformClock.ReplayDt && steps++ < 4 && _liveStop is null)
            {
                _liveAccumulator -= PlatformClock.ReplayDt;
                if (!_liveReplay)
                {
                    _liveInput!.DrainBeforePresent();
                }

                long before = _liveSession.PresentCount;
                bool wasPaused = _liveSession.Game.Paused;
                AdvanceLiveCore();
                if (!_liveReplay && wasPaused != _liveSession.Game.Paused)
                {
                    // A batch containing Escape plus another key/button must not leave held/once input waiting
                    // for the menu's delayed admission, nor carry pending relative motion across Shutdown/Init.
                    _liveInput!.ReleaseAll();
                }
                if (_liveSession.PresentCount != before)
                {
                    _livePerfPresents++;
                    // Presentation has history (HUD bars/ammo easing), so every Present updates it, even if Godot
                    // will display only the last of several catch-up frames. Core Render callbacks already ran.
                    UpdateLivePresentation();
                    _liveTrace?.Write(_liveSession);
                }

                CheckLiveEnd();
                UpdateLiveNotice();
            }
        }

        bool settle = _liveEndPresent is null || _liveStop is not null;
        if (settle && (_capture is not null || _liveEndPresent is not null) && ++_frames >= 4)
        {
            if (_remaster is not null && System.Environment.GetEnvironmentVariable("HALO_TEST_TOGGLE") == "1")
            {
                double t1 = _remaster.Toggle();
                double t2 = _remaster.Toggle();
                GD.Print($"HALO_TOGGLE_VERIFY flip_to_other_ms={t1:F3} flip_back_ms={t2:F3} unique_materials={_remaster.UniqueMaterials} surfaces={_remaster.RegisteredMaterials}");
            }

            int exitCode = _liveFailure ? 1 : 0;
            if (_capture is not null && !SaveViewportCapture(_view, _capture, $"present={_liveSession.PresentCount}"))
            {
                _liveFailure = true;
                exitCode = 1;
            }

            ReleaseStep("live log", FinishLiveLog);
            QuitHost(exitCode);
        }
    }

    private void AdvanceLiveCore()
    {
        if (LiveTerminal) return;
        LevelSession session = _liveSession!;
        long before = session.PresentCount;
        try
        {
            if (_liveSoundSources is not null) _liveSoundSources.CheckOptions(session.Input.PauseMenuHost!.Options);
            session.AdvanceToNextPresent();
            if (_liveSoundSources is not null) _liveSoundSources.CheckOptions(session.Input.PauseMenuHost!.Options);
            if (session.PresentCount != before)
            {
                AccumulateCloudDrift(session);
            }
        }
        catch (NotSupportedException e)
        {
            _liveFailure = true;
            _liveStop = $"Preview stopped at an unsupported behavior.\n{e.Message}";
            GD.PrintErr($"HOST_LIVE_UNSUPPORTED present={session.PresentCount}: {e}");
            DisposeLiveAudio();
        }
    }

    private void FailLive(Exception error)
    {
        CancelLiveAudioStartup();
        _liveFailure = true;
        _liveFocused = false;
        _liveAccumulator = 0;
        _liveStop = "The preview stopped after an error. See the host log for details.";
        GD.PrintErr($"HOST_LIVE_ERROR present={_liveSession?.PresentCount}: {error}");
        DisposeLiveAudio();
        _liveInput?.SetFocused(false);
        ReleaseLiveMouse();
        UpdateLiveNotice();
    }

    private void CheckLiveEnd()
    {
        if (_liveStop is null && _liveSession is { } session)
        {
            if (session.Ended)
            {
                if (_liveAudioEnabled) session.ReleaseSoundForRestartOrReturn();
                _liveStop = $"Level ended: {session.Game.Quit}.\nReturn to the front end is not available in this preview.";
            }
            else if (_liveEndPresent is { } end && session.PresentCount >= end)
            {
                _liveStop = "Preview complete.";
            }
        }

        if (_liveStop is not null)
        {
            DisposeLiveAudio();
            _liveInput?.SetFocused(false);
            _liveAccumulator = 0;
        }
    }

    private void UpdateLiveNotice()
    {
        if (_liveSession is not { } session || _liveNotice is null || _liveBanner is null)
        {
            return;
        }

        string modeTag = _remaster?.IsRemastered == true ? "REMASTERED (Forward+ Vulkan)" : "CLASSIC 2003";
        double fps = Engine.GetFramesPerSecond();
        double ms = fps > 0.01 ? 1000.0 / fps : 0.0;
        string audio = _liveAudioEnabled ? "live audio" : "silent";
        _liveBanner.Text = $"[F1] {modeTag} · {fps:F0} FPS ({ms:F1} ms) · Level 100 ({audio})" + (session.Game.State == GameState.Panning ? " · Enter skips intro" : " · Esc pauses");
        _liveNotice.Text = _liveStop ?? (!_liveReplay && !_liveFocused
            ? "Preview suspended while this window is unfocused."
            : session.Game.Paused ? (_liveReplay ? "Recorded pause — following the tape.\nPhysical input is disabled during replay."
                : "Paused — Esc resumes.\nOther pause-menu options are not available in this preview.") : "");
        _liveNotice.Visible = _liveNotice.Text.Length != 0;
        bool capture = !_liveReplay && _liveFocused && _liveStop is null && !session.Game.Paused;
        if (capture && !_liveOwnsMouse)
        {
            _livePreviousMouseMode = Input.MouseMode;
            Input.MouseMode = Input.MouseModeEnum.Captured;
            _liveOwnsMouse = true;
        }
        else if (!capture)
        {
            ReleaseLiveMouse();
        }
    }

    private void ReleaseLiveMouse()
    {
        if (_liveOwnsMouse)
        {
            Input.MouseMode = _livePreviousMouseMode;
            _liveOwnsMouse = false;
        }
    }

    private void UpdateLivePresentation()
    {
        LevelSession session = _liveSession!;
        if (!_liveDraw || _liveCamera is null || session.Game.GetCurrentCamera(0) is not { } camera)
        {
            return;
        }

        (FVector pos, FMatrix ori, float zoom) = Interpolated(camera, session.Game.Loop.Fraction2);
        Place(_liveCamera, pos, ori, zoom);
        if (_liveSky is not null)
        {
            _liveSky.Position = ToGodot(pos);
        }

        _liveTerrain!.Update(_liveTerrain.ChooseLevels(_landscapeView), new Vector2(_cloudU, _cloudV));
        _liveMeshes!.Update(session);
        if (_liveStartUniqueMaterials < 0 && _remaster is not null)
        {
            _liveStartUniqueMaterials = _remaster.UniqueMaterials;
            _liveStartSurfaces = _remaster.RegisteredMaterials;
        }
        _liveWater?.Update(pos, ori, _waterAngle);
        _liveSurf?.Update(pos, ori, _waterAngle, _waterScroll);
        _liveHud?.Dispose();
        _liveHud = null;
        _liveBattleLine?.Dispose();
        _liveBattleLine = null;
        _liveParticles?.Dispose();
        _liveParticles = null;

        var engine = session.Game.GetPlayer(0)?.BattleEngine;
        bool showHud = session.Game.GetPlayer(0) is not null && camera.GetShowHud();
        Vector2 hudScale = HudScaleFor(_view!.Size);
        if (session.PresentCount > 3 && showHud && engine is BattleEngine be && !be.IsDying)
        {
            // RenderOverlayForViewpoint's order: the world's targets, the compass and panels, then the crosshair and guns.
            // All 2D HUD views are authored in 640x480 space; scale the HUD root to the live SubViewport and map 3D
            // unprojected coordinates back into 640x480 so crosshair, compass, radar, and world target locks stay aligned.
            float frameLength = session.Context.Particles?.RenderFrameLength ?? 1.0f;
            Camera3D view3d = _liveCamera;
            (Node2D targets, Node2D cross, Node2D guns) = HudTargetsView.Build(be, camera,
                session.Context.Particles?.World.HudObjectivePoints ?? [], session.Context.Particles?.World.HudSpeakerPoint, _hudTargets, frameLength, session.Game.Loop.Fraction,
                session.Context.Events.Time, p =>
                {
                    if (view3d.IsPositionBehind(ToGodot(p)))
                    {
                        return null;
                    }
                    Vector2 sp = view3d.UnprojectPosition(ToGodot(p));
                    return new Vector2(sp.X / hudScale.X, sp.Y / hudScale.Y);
                },
                _liveTextures!);
            var hud = new Node2D { Name = "HudPasses", Scale = hudScale };
            hud.AddChild(targets);
            if (_targetBox is not null)
            {
                hud.AddChild(_targetBox.Update(session.Context.Particles?.World.HudTarget, session.Context.Events.Time, _liveTextures!));
            }

            hud.AddChild(HudView.Build(be, _liveTextures!, session.Context.World.ObjectiveThings.ToList(),
                ref _lastHealth, ref _lastEnergy, _dial ??= _liveFiles!.Read(@"data\Dial.raw").Bytes,
                session.Game.Loop.Fraction, session.Context.World.UnitNB.ToList(), _ammo, frameLength, _liveHudTextures, crosshair: false));
            hud.AddChild(cross);
            hud.AddChild(guns);
            _liveHud = new TransientHostView(hud);
            _view!.AddChild(_liveHud.Node);
        }

        if (showHud && session.Context.InfluenceMap is { } influence)
        {
            _liveHudPresents++;
            var nodes = influence.Nodes.ToList();
            _battleLine ??= BattleLineData.Build(session.Context.Map, nodes);
            Node2D blNode = BattleLineView.Build(_battleLine, nodes, engine as BattleEngine,
                session.Context.World.ObjectiveThings.ToList(), session.Context.World.SquadNB.ToList(),
                session.Context.Events.Time, _liveTextures!,
                OnslaughtRebuild.Parity.Script.ScriptRuntime.Of(session.Context).MessageBox?.Current is not null);
            blNode.Scale = hudScale;
            _liveBattleLine = new TransientHostView(blNode);
            _view!.AddChild(_liveBattleLine.Node);
        }

        if (session.Context.Particles is { } particles)
        {
            _liveParticles = new TransientHostView(ParticleView.Build(particles.Manager, _liveTextures!, pos, ori, session.Context.Events.Time));
            _liveWorld!.AddChild(_liveParticles.Node);
        }
    }

    private void FinishLiveLog()
    {
        if (!_liveFinished && _liveSession is { } session)
        {
            _liveFinished = true;
            double avgMs = _livePerfFrames > 0 ? _livePerfMsSum / _livePerfFrames : 0.0;
            double fps = avgMs > 0.0001 ? 1000.0 / avgMs : 0.0;
            GD.Print($"HALO_LIVE_PERF mode={(_remaster?.IsRemastered == true ? "remaster" : "classic")} size={_view?.Size.X ?? 0}x{_view?.Size.Y ?? 0} " +
                $"render_frames={_livePerfFrames} presents={_livePerfPresents} hud_presents={_liveHudPresents} avg_ms={avgMs:F3} max_ms={_livePerfMsMax:F3} fps={fps:F1} " +
                $"unique_materials_start={_liveStartUniqueMaterials} unique_materials_end={_remaster?.UniqueMaterials ?? 0} " +
                $"mesh_classic_pool={_liveMeshView?.UniqueClassicMaterials ?? 0} mesh_remaster_pool={_liveMeshView?.UniqueRemasterMaterials ?? 0} " +
                $"surfaces_start={_liveStartSurfaces} surfaces_end={_remaster?.RegisteredMaterials ?? 0} " +
                $"terrain_cache_uploads={_liveTerrain?.CacheUploads ?? 0} terrain_chunk_rebuilds={_liveTerrain?.ChunkRebuilds ?? 0}");
            GD.Print($"HOST_LIVE_DONE present={session.PresentCount} time={session.Context.Events.Time:R} state={session.Game.State} quit={session.Game.Quit} " +
                $"ended={session.Ended} failure={_liveFailure} things={_liveMeshes?.ThingCount} parts={_liveMeshes?.PartCount} " +
                $"discarded_wall_seconds={_liveDiscardedSeconds:R}");
        }
    }

    /// <summary>Ends the current mode's run: the flow run and its log, or the live session's audio, input and views.</summary>
    private void ReleaseMode()
    {
        if (TakeExitFault("release-throw"))
        {
            throw ExitFaultError("release-throw");
        }

        if (_flowMode)
        {
            // FinishFlow ends the run and its log; if it throws part way, each remaining part is ended on its own.
            if (_flowRun is not null)
            {
                ReleaseStep("flow finish", FinishFlow);
            }

            ReleaseStep("flow keyboard", () => _flowKeyboard?.Stop());
            ReleaseStep("flow trace", () => _flowTrace?.Dispose());
            ReleaseStep("flow run", () => _flowRun?.Dispose());
            _flowKeyboard = null;
            _flowTrace = null;
            _flowRun = null;
            return;
        }

        if (!_liveMode || _liveDisposed)
        {
            return;
        }

        _liveDisposed = true;
        ReleaseStep("live audio startup", CancelLiveAudioStartup);
        ReleaseStep("live audio", DisposeLiveAudio);
        ReleaseStep("live log", FinishLiveLog);
        ReleaseStep("live focus signals", () =>
        {
            if (_liveWindow is not null && GodotObject.IsInstanceValid(_liveWindow))
            {
                _liveWindow.FocusEntered -= LiveFocusEntered;
                _liveWindow.FocusExited -= LiveFocusExited;
            }
        });
        ReleaseStep("live input", () => _liveInput?.SetFocused(false));
        ReleaseStep("live mouse", ReleaseLiveMouse);
        ReleaseStep("live trace", () => _liveTrace?.Dispose());
        ReleaseStep("live particles manager", () => _liveSession?.Context.Particles?.Manager.Shutdown());
        _liveTrace = null;
        _liveSession = null;
        ReleaseStep("live textures", () => _liveTextures?.Release());
        _liveTextures = null;
        _liveFiles = null;
        if (_liveAudioTeardownFailed)
        {
            // DisposeLiveAudio logs and absorbs its own failure; at shutdown it still fails the exit.
            _releaseFailures++;
        }
    }

    private void CancelLiveAudioStartup()
    {
        _liveAudioStartup?.Cancel();
        _liveAudioStartup = null;
    }

    private bool _liveAudioTeardownFailed;

    private void DisposeLiveAudio()
    {
        try
        {
            if (_liveDisposed && TakeExitFault("audio-teardown")) throw ExitFaultError("audio-teardown");
            _liveSoundDevice?.Dispose();
        }
        catch (Exception e) { GD.PrintErr($"HOST_AUDIO_TEARDOWN_ERROR: {e}"); _liveFailure = true; _liveAudioTeardownFailed = true; }
        finally
        {
            _liveSoundDevice = null;
            try { _liveSoundPlayers?.Dispose(); }
            catch (Exception e) { GD.PrintErr($"HOST_AUDIO_TEARDOWN_ERROR: {e}"); _liveFailure = true; _liveAudioTeardownFailed = true; }
            finally { _liveSoundPlayers = null; }
        }
    }
}
