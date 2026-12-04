namespace RotationSolver.Rotations.Melee.Ninja;

[Rotation("rurunNIN", CombatType.PvE, GameVersion = "7.58", RotationType = RotationType.Reborn, Description =
"Personal Ninja rotation. Buff Rush opener, scripted odd (1m) and even (2m) burst windows, Suiton prep, Kassatsu/Hyosho, Ninki rules, positionals, uptime tools and combo filler.")]
[SourceCode(Path = "main/Rotations/Melee/Ninja/rurunNIN.cs")]
public sealed class rurunNIN : NinjaRotation
{
    #region Config
    [RotationConfig(CombatType.PvE, Name = "Use Buff Rush opener when combat starts or after a raise")]
    public bool UseBuffRush { get; set; } = true;

    [RotationConfig(CombatType.PvE, Name = "Buff Rush: use Forked Raiju instead of Fleeting Raiju")]
    public bool BuffRushForked { get; set; } = false;

    [RotationConfig(CombatType.PvE, Name = "Use scripted burst windows after the opener (odd 1m / even 2m)")]
    public bool UseBurstWindows { get; set; } = true;
    #endregion

    #region Sequence Definition
    private enum StepKind { Ninjutsu, Gcd, Ability, TenChiJin, Filler }
    private enum OpenerState { Waiting, Running, Done }

    // The opener reaches Kunai's Bane about 9s in, so only start it if Kunai's Bane is up within this many seconds
    private const float OpenerReadyWindow = 10f;

    // Start Suiton prep once Kunai's Bane has less than this many seconds of cooldown left
    private const float SuitonPrepWindow = 22f;

    // Odd windows start this many seconds before Kunai's Bane is ready, so the lead GCD runs while it finishes
    private const float OddLeadSeconds = 2.5f;

    // Even windows start with Dokumori + Kunai's Bane weaves, so they start almost on cooldown
    private const float EvenLeadSeconds = 0.5f;

    // Minimum seconds between two scripted windows (guards against re-triggering a failed window)
    private const double MinWindowGap = 25;

    // An oGCD step is skipped when its ability was unavailable at step start and won't be back within this many seconds
    private const float AbilityWaitWindow = 1.5f;

    // An oGCD step holds the filler GCD for at most this many seconds
    private const double AbilityHoldSeconds = 1.5;

    // A ninjutsu aim that never started is dropped after this many seconds
    private const double StaleAimSeconds = 4;

    // A half-pressed mudra with no aim is finished after this many seconds
    private const double OrphanMudraSeconds = 0.7;

    private sealed class Step
    {
        public StepKind Kind { get; }
        public Func<IBaseAction>? Action { get; }
        public double Timeout { get; }
        public bool SpendsNinki { get; }
        public bool SpendsRaiju { get; }
        public bool SkipChecks { get; }
        public Func<bool>? Needs { get; }
        public bool PreferPhantom { get; }

        public Step(StepKind kind, Func<IBaseAction>? action, double timeout,
            bool spendsNinki = false, bool spendsRaiju = false, bool skipChecks = false,
            Func<bool>? needs = null, bool preferPhantom = false)
        {
            Kind = kind;
            Action = action;
            Timeout = timeout;
            SpendsNinki = spendsNinki;
            SpendsRaiju = spendsRaiju;
            SkipChecks = skipChecks;
            Needs = needs;
            PreferPhantom = preferPhantom;
        }
    }

    private OpenerState _state = OpenerState.Waiting;
    private OpenerState _lastSeenState = OpenerState.Waiting;
    private DateTime _stateSince = DateTime.UtcNow;
    private List<Step>? _steps;
    private string _windowName = "-";
    private DateTime _windowStarted = DateTime.MinValue;
    private int _step;
    private DateTime _stepStart = DateTime.UtcNow;
    private int _ninkiAtStep;
    private int _raijuAtStep;
    private int _gcdCountAtStep;
    private bool _cdAtStart;
    private string _skipped = "";
    private bool _wasDead;
    private bool _realign;

    private int _gcdCount;
    private float _prevWeaponRemain;
    private DateTime _aimSince = DateTime.UtcNow;
    private DateTime _clearTime = DateTime.MinValue;
    private string _clearReason = "";
    private DateTime? _orphanSince;

    private bool KunaisBaneReadySoon =>
        !KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(OpenerReadyWindow);

    private static new int RaijuStacks => StatusHelper.PlayerStatusStack(true, StatusID.RaijuReady);

    private bool HasTenCharge => TenPvE.Cooldown.CurrentCharges >= 1;

    // Forked Raiju only when RSR allows it right now; otherwise Fleeting Raiju
    private IBaseAction RaijuAction =>
        BuffRushForked && ForkedRaijuPvE.CanUse(out _) ? ForkedRaijuPvE : FleetingRaijuPvE;

    private static string StepName(Step s) =>
        s.Action != null ? s.Action().ToString() ?? "?" : s.PreferPhantom ? "Filler/PK" : "Filler";

    private static bool OnCooldownForGood(IBaseAction a) =>
        a.Cooldown.IsCoolingDown && !a.Cooldown.WillHaveOneCharge(AbilityWaitWindow);

    // Buff Rush opener
    private List<Step> BuildOpenerSteps() => new()
    {
        new(StepKind.Ninjutsu, () => SuitonPvE, 12),
        new(StepKind.Ability, () => KassatsuPvE, 3),
        new(StepKind.Gcd, () => SpinningEdgePvE, 5),
        new(StepKind.Ability, () => DokumoriPvE, 4, skipChecks: true),
        new(StepKind.Gcd, () => GustSlashPvE, 5),
        new(StepKind.Ability, () => BunshinPvE, 3, spendsNinki: true),
        new(StepKind.Ability, () => KunaisBanePvE, 3, skipChecks: true),
        new(StepKind.Ninjutsu, () => HyoshoRanryuPvE, 12),
        new(StepKind.Ability, () => DreamWithinADreamPvE, 3),
        new(StepKind.Ninjutsu, () => RaitonPvE, 12),
        new(StepKind.Ability, () => TenChiJinPvE, 3),
        new(StepKind.TenChiJin, () => TenChiJinPvE, 8),
        new(StepKind.Ability, () => MeisuiPvE, 3),
        new(StepKind.Gcd, () => RaijuAction, 5, spendsRaiju: true),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true),
        new(StepKind.Ability, () => TenriJindoPvE, 3),
        new(StepKind.Ninjutsu, () => RaitonPvE, 12),
        new(StepKind.Gcd, () => RaijuAction, 5, spendsRaiju: true),
        new(StepKind.Gcd, () => RaijuAction, 5, spendsRaiju: true),
        new(StepKind.Gcd, () => PhantomKamaitachiPvE, 5),
        new(StepKind.Gcd, () => ArmorCrushPvE, 5),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true),
    };

    // Odd (1m) window: Kunai's Bane > Hyosho (if Kassatsu) or Raiton > DWaD > Raiton > Raiju > Raiton > Raiju > extra GCDs, Bhava in every weave with Ninki
    private List<Step> BuildOddSteps() => new()
    {
        new(StepKind.Filler, null, 5),
        new(StepKind.Ability, () => KunaisBanePvE, 3, skipChecks: true),
        new(StepKind.Ninjutsu, () => HyoshoRanryuPvE, 12, needs: () => HasKassatsu),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => !HasKassatsu && HasTenCharge),
        new(StepKind.Ability, () => DreamWithinADreamPvE, 3),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => HasTenCharge),
        new(StepKind.Gcd, () => FleetingRaijuPvE, 5, spendsRaiju: true, needs: () => RaijuStacks > 0),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => HasTenCharge),
        new(StepKind.Gcd, () => FleetingRaijuPvE, 5, spendsRaiju: true, needs: () => RaijuStacks > 0),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Filler, null, 5, preferPhantom: true),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Filler, null, 5),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
    };

    // Even (2m) window: Dokumori + Kunai's Bane > Hyosho (if Kassatsu) or Raiton > DWaD > Raiton > TCJ > Meisui > Raiju > Zesho > Tenri > Raiton > Raiju x2 > extra GCDs
    private List<Step> BuildEvenSteps() => new()
    {
        new(StepKind.Ability, () => DokumoriPvE, 4, skipChecks: true),
        new(StepKind.Ability, () => KunaisBanePvE, 3, skipChecks: true),
        new(StepKind.Ninjutsu, () => HyoshoRanryuPvE, 12, needs: () => HasKassatsu),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => !HasKassatsu && HasTenCharge),
        new(StepKind.Ability, () => DreamWithinADreamPvE, 3),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => HasTenCharge),
        new(StepKind.Ability, () => TenChiJinPvE, 3),
        new(StepKind.TenChiJin, () => TenChiJinPvE, 8),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki > 50),
        new(StepKind.Ability, () => MeisuiPvE, 3),
        new(StepKind.Gcd, () => FleetingRaijuPvE, 5, spendsRaiju: true, needs: () => RaijuStacks > 0),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Ability, () => TenriJindoPvE, 3),
        new(StepKind.Ninjutsu, () => RaitonPvE, 8, needs: () => HasTenCharge),
        new(StepKind.Gcd, () => FleetingRaijuPvE, 5, spendsRaiju: true, needs: () => RaijuStacks > 0),
        new(StepKind.Gcd, () => FleetingRaijuPvE, 5, spendsRaiju: true, needs: () => RaijuStacks > 0),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Filler, null, 5),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Filler, null, 5, preferPhantom: true),
        new(StepKind.Ability, () => BhavacakraPvE, 3, spendsNinki: true, needs: () => Ninki >= 50),
        new(StepKind.Filler, null, 5),
    };

    private Step? CurrentStep =>
        _state == OpenerState.Running && _steps != null && _step < _steps.Count ? _steps[_step] : null;
    #endregion

    #region Ninjutsu State
    private IBaseAction? _lastNinActionAim = null;
    private IBaseAction? _ninActionAim = null;
    private static bool NoActiveNinjutsu => AdjustId(ActionID.NinjutsuPvE) == ActionID.NinjutsuPvE;
    private static bool RabbitMediumCurrent => AdjustId(ActionID.NinjutsuPvE) == ActionID.RabbitMediumPvE;
    private static bool FumaShurikenCurrent => AdjustId(ActionID.NinjutsuPvE) == ActionID.FumaShurikenPvE;
    private static bool RaitonCurrent => AdjustId(ActionID.NinjutsuPvE) == ActionID.RaitonPvE;
    private static bool SuitonCurrent => AdjustId(ActionID.NinjutsuPvE) == ActionID.SuitonPvE;
    private static bool HyoshoRanryuCurrent => AdjustId(ActionID.NinjutsuPvE) == ActionID.HyoshoRanryuPvE;

    public override void DisplayRotationStatus()
    {
        double clearAgo = _clearTime == DateTime.MinValue ? -1 : (DateTime.UtcNow - _clearTime).TotalSeconds;

        ImGui.Text($"Sequence: {_windowName} | {_state}, step {_step}/{_steps?.Count ?? 0}");
        ImGui.Text($"Skipped steps: {_skipped}");
        ImGui.Text($"Realign pending: {_realign}");
        ImGui.Text($"Ninjutsu aim: {_ninActionAim}");
        ImGui.Text($"Ninjutsu ID: {AdjustId(ActionID.NinjutsuPvE)}");
        ImGui.Text($"Executing mudra: {IsExecutingMudra} | Orphan since: {_orphanSince?.ToString("HH:mm:ss") ?? "-"}");
        ImGui.Text($"Last aim clear: {_clearReason} ({clearAgo:0.0}s ago)");
        ImGui.Text($"GCD count: {_gcdCount}");
        ImGui.Text($"Ten charges: {TenPvE.Cooldown.CurrentCharges}/{TenPvE.Cooldown.MaxCharges} | Kassatsu: {HasKassatsu}");
        ImGui.Text($"NoNinjutsu: {NoNinjutsu} | ShadowWalker: {IsShadowWalking} | KB on target: {InTrickAttack}");
        ImGui.Text($"Ninki: {Ninki} | Raiju: {RaijuStacks} | Kazematoi: {Kazematoi}");
    }

    private void SetNinjutsu(IBaseAction act)
    {
        if (act == null || AdjustId(ActionID.NinjutsuPvE) == ActionID.RabbitMediumPvE)
        {
            return;
        }

        if (_ninActionAim != null && IsLastAction(false, TenPvE, JinPvE, ChiPvE, FumaShurikenPvE_18873, FumaShurikenPvE_18874, FumaShurikenPvE_18875))
        {
            return;
        }

        if (_ninActionAim != act)
        {
            _ninActionAim = act;
            _aimSince = DateTime.UtcNow;
        }
    }

    private void ClearNinjutsu(string why = "")
    {
        if (_ninActionAim != null)
        {
            _clearReason = $"{_ninActionAim} <- {why}";
            _clearTime = DateTime.UtcNow;
            _lastNinActionAim = _ninActionAim;
            _ninActionAim = null;
        }
    }

    private void ClearFinishedNinjutsu()
    {
        // Don't clear while a mudra is actively being executed
        if (IsExecutingMudra)
            return;

        if (IsLastAction(false, FumaShurikenPvE, KatonPvE, RaitonPvE, HyotonPvE, DotonPvE, SuitonPvE)
            || (IsShadowWalking && _ninActionAim == SuitonPvE)
            || (_ninActionAim == HyoshoRanryuPvE && IsLastGCD(false, HyoshoRanryuPvE)))
        {
            ClearNinjutsu("finished");
            return;
        }

        // Only clear a stale Hyosho aim if Kassatsu is gone AND enough time has passed
        // (the original !HasKassatsu check was clearing mid-mudra when Kassatsu ticked down)
        if (_ninActionAim == HyoshoRanryuPvE && !HasKassatsu && NoActiveNinjutsu
            && (DateTime.UtcNow - _aimSince).TotalSeconds > 2.0)
        {
            ClearNinjutsu("kassatsu expired");
        }
    }
    #endregion

    #region Filler Ninjutsu Planning
    private void ChoiceFillerNinjutsu()
    {
        if (_ninActionAim != null || !NoActiveNinjutsu || IsExecutingMudra)
        {
            return;
        }

        // Priority 1: Hyosho when both Kassatsu and Kunai's Bane are active
        if (HasKassatsu && InTrickAttack && HyoshoRanryuPvE.EnoughLevel && !IsLastGCD(false, HyoshoRanryuPvE))
        {
            SetNinjutsu(HyoshoRanryuPvE);
            return;
        }

        // Priority 2: Hyosho when Kassatsu is about to expire (don't waste it)
        if (HasKassatsu)
        {
            bool expiring = StatusHelper.PlayerWillStatusEndGCD(2, 0, true, StatusID.Kassatsu);

            if (expiring && HyoshoRanryuPvE.EnoughLevel && !IsLastGCD(false, HyoshoRanryuPvE))
            {
                SetNinjutsu(HyoshoRanryuPvE);
                return;
            }

            // Kassatsu is up but KB isn't - use Raiton instead (don't waste Kassatsu on Suiton)
            if (!InTrickAttack && RaitonPvE.EnoughLevel)
            {
                SetNinjutsu(RaitonPvE);
                return;
            }

            return;
        }

        // Priority 3: Suiton prep for upcoming Kunai's Bane
        bool kunaiNear = KunaisBanePvE.EnoughLevel
            && (!KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(SuitonPrepWindow));

        bool windowRecentlyEnded = _windowStarted != DateTime.MinValue
            && (DateTime.UtcNow - _windowStarted).TotalSeconds < MinWindowGap;

        if (SuitonPvE.EnoughLevel && kunaiNear && !IsShadowWalking && HasTenCharge
            && !windowRecentlyEnded)
        {
            SetNinjutsu(SuitonPvE);
        }
    }

    private bool QueueUptimeRaiton()
    {
        if (_ninActionAim != null || HasKassatsu || !RaitonPvE.EnoughLevel)
            return false;

        // Never queue uptime raiton during Shadow Walker or Kunai's Bane —
        // we need those Ten charges for the burst window's Suiton/Hyosho.
        if (IsShadowWalking || InTrickAttack)
            return false;

        // Don't steal Ten charges when Kunai's Bane is approaching
        // (SuitonPrepWindow + a buffer so the prep has time to resolve).
        if (KunaisBanePvE.EnoughLevel
            && KunaisBanePvE.Cooldown.WillHaveOneCharge(SuitonPrepWindow + 8f))
            return false;

        // Don't queue if a sequence is running
        if (_state == OpenerState.Running)
            return false;

        if (TenPvE.Cooldown.CurrentCharges < TenPvE.Cooldown.MaxCharges)
            return false;

        if (RaijuStacks >= 3)
            return false;

        SetNinjutsu(RaitonPvE);
        return true;
    }

    // A half-pressed mudra with no aim would freeze the rotation until the mudra timer runs out; finish it instead
    private bool FinishOrphanMudra(out IAction? act)
    {
        act = null;

        if (_ninActionAim != null || NoActiveNinjutsu || HasTenChiJin || RabbitMediumCurrent)
        {
            return false;
        }

        if (_orphanSince == null || (DateTime.UtcNow - _orphanSince.Value).TotalSeconds < OrphanMudraSeconds)
        {
            return false;
        }

        // Kassatsu is up: continue as Hyosho so it isn't wasted on a plain ninjutsu
        if (HasKassatsu)
        {
            SetNinjutsu(HyoshoRanryuPvE);
            return false;
        }

        if (RaitonCurrent && RaitonPvE.CanUse(out act))
        {
            return true;
        }

        if (SuitonCurrent && SuitonPvE.CanUse(out act))
        {
            return true;
        }

        if (HyoshoRanryuCurrent && HyoshoRanryuPvE.CanUse(out act, skipAoeCheck: true))
        {
            return true;
        }

        if (FumaShurikenCurrent && FumaShurikenPvE.CanUse(out act))
        {
            return true;
        }

        return false;
    }
    #endregion

    #region Sequence Control
    private void TrackGcds()
    {
        float w = WeaponRemain;

        if (w > _prevWeaponRemain + 0.3f)
        {
            _gcdCount++;
        }

        _prevWeaponRemain = w;
    }

    protected override void OnFrameUpdate()
    {
        TrackGcds();

        if (NoActiveNinjutsu || _ninActionAim != null)
        {
            _orphanSince = null;
        }
        else
        {
            _orphanSince ??= DateTime.UtcNow;
        }

        if (IsInCountdown)
        {
            return;
        }

        if (_state != _lastSeenState)
        {
            _lastSeenState = _state;
            _stateSince = DateTime.UtcNow;
        }

        if (Player != null && Player.IsDead)
        {
            _wasDead = true;
            ResetOpener();
            return;
        }

        if (_wasDead)
        {
            _wasDead = false;
            _realign = true;
        }

        if (!InCombat)
        {
            ResetOpener();
            return;
        }

        bool newPull = CombatElapsedLess(2)
            && _state != OpenerState.Waiting
            && (DateTime.UtcNow - _stateSince).TotalSeconds > 8;

        if (newPull)
        {
            ResetOpener();
        }

        ClearFinishedNinjutsu();
        UpdateOpener();

        if (_state == OpenerState.Done && HasHostilesInMaxRange)
        {
            // Drop an aim that never started (for example no Ten charge available)
            if (_ninActionAim != null && NoActiveNinjutsu && (DateTime.UtcNow - _aimSince).TotalSeconds > StaleAimSeconds)
            {
                ClearNinjutsu("stale aim");
            }

            if (UseBurstWindows)
            {
                TryStartWindow();
            }

            if (_state == OpenerState.Done)
            {
                ChoiceFillerNinjutsu();
            }
        }
    }

    private void ResetOpener()
    {
        _state = OpenerState.Waiting;
        _step = 0;
        ClearNinjutsu("reset");
    }

    // Starts an odd or even window when Kunai's Bane is (almost) ready and Shadow Walker is up
    private void TryStartWindow()
    {
        if (_ninActionAim != null || !NoActiveNinjutsu || IsExecutingMudra || HasTenChiJin)
        {
            return;
        }

        if (!KunaisBanePvE.EnoughLevel || !IsShadowWalking)
        {
            return;
        }

        if ((DateTime.UtcNow - _windowStarted).TotalSeconds < MinWindowGap)
        {
            return;
        }

        bool even = DokumoriPvE.EnoughLevel && !DokumoriPvE.Cooldown.IsCoolingDown;
        float lead = even ? EvenLeadSeconds : OddLeadSeconds;

        bool kunaiReady = !KunaisBanePvE.Cooldown.IsCoolingDown
            || KunaisBanePvE.Cooldown.WillHaveOneCharge(lead);

        if (!kunaiReady)
        {
            return;
        }

        _steps = even ? BuildEvenSteps() : BuildOddSteps();
        _windowName = even ? "Even (2m)" : "Odd (1m)";
        BeginSequence();
    }

    private void BeginSequence()
    {
        _state = OpenerState.Running;
        _step = 0;
        _skipped = "";
        _windowStarted = DateTime.UtcNow;
        StartStep();
    }

    private void UpdateOpener()
    {
        if (_state == OpenerState.Waiting)
        {
            bool levelOk = UseBuffRush && TenriJindoPvE.EnoughLevel && KunaisBanePvE.EnoughLevel;
            bool timingOk = CombatElapsedLess(5) || _realign;

            if (levelOk && timingOk && KunaisBaneReadySoon)
            {
                _steps = BuildOpenerSteps();
                _windowName = "Opener";
                _realign = false;
                BeginSequence();
            }
            else
            {
                _state = OpenerState.Done;
                _realign = false;
            }

            return;
        }

        if (_state != OpenerState.Running || _steps == null)
        {
            return;
        }

        var s = _steps[_step];

        // Never skip or time out a ninjutsu step while its mudras are mid-way —
        // BUT if the mudra has been stuck for longer than the buff duration (~6s),
        // force-clear it so the sequence can recover.
        if (s.Kind == StepKind.Ninjutsu && (!NoActiveNinjutsu || IsExecutingMudra))
        {
            double mudraAge = (DateTime.UtcNow - _stepStart).TotalSeconds;
            if (mudraAge > 7.0)
            {
                // Mudra is stuck (buff should have expired by now). Force cleanup.
                ClearNinjutsu("stuck mudra timeout");
                _skipped += $"[{_step}] {StepName(s)}(stuck) ";
                AdvanceStep();
                return;
            }
            return;
        }

        double age = (DateTime.UtcNow - _stepStart).TotalSeconds;
        bool timedOut = age > s.Timeout;
        bool complete = IsStepComplete(s, age);
        bool needsOk = s.Needs == null || s.Needs();

        if (!complete && !timedOut)
        {
            if (!needsOk && age > 0.8)
            {
                _skipped += $"[{_step}] {StepName(s)}(n/a) ";
                AdvanceStep();
                return;
            }

            if (s.Kind == StepKind.Ability && s.Action != null && _cdAtStart && age > 0.3)
            {
                _skipped += $"[{_step}] {StepName(s)}(cd) ";
                AdvanceStep();
                return;
            }
        }

        if (!complete && timedOut)
        {
            _skipped += $"[{_step}] {StepName(s)}(late) ";
        }

        if (complete || timedOut)
        {
            AdvanceStep();
            return;
        }

        // Only start mudras once the step's own requirement holds (avoids half-finished mudra states)
        if (s.Kind == StepKind.Ninjutsu && _ninActionAim == null && s.Action != null && needsOk)
        {
            SetNinjutsu(s.Action());
        }
    }

    private void StartStep()
    {
        _stepStart = DateTime.UtcNow;
        _ninkiAtStep = Ninki;
        _raijuAtStep = RaijuStacks;
        _gcdCountAtStep = _gcdCount;

        var cur = _steps != null && _step < _steps.Count ? _steps[_step] : null;
        _cdAtStart = cur is { Kind: StepKind.Ability, Action: not null } && OnCooldownForGood(cur.Action());
    }

    private void AdvanceStep()
    {
        _step++;

        // Don't clear the ninjutsu aim if a mudra is still being executed —
        // the next step might be a ninjutsu step that reuses the same aim,
        // or the mudra still needs to resolve.
        if (!IsExecutingMudra && NoActiveNinjutsu)
        {
            ClearNinjutsu("step advance");
        }

        if (_steps == null || _step >= _steps.Count)
        {
            _state = OpenerState.Done;
            return;
        }

        StartStep();
    }

    private bool IsStepComplete(Step s, double age)
    {
        if (s.Kind == StepKind.TenChiJin)
        {
            return IsLastAction(false, SuitonPvE_18881) || (age > 1.5 && !HasTenChiJin);
        }

        if (s.Kind == StepKind.Filler)
        {
            return age > 0.1 && _gcdCount > _gcdCountAtStep;
        }

        if (s.SpendsNinki)
        {
            return Ninki < _ninkiAtStep;
        }

        if (s.SpendsRaiju)
        {
            return RaijuStacks < _raijuAtStep;
        }

        return s.Action != null && IsLastAction(false, s.Action());
    }
    #endregion

    #region oGCD Logic
    protected override bool EmergencyAbility(IAction nextGCD, out IAction? act)
    {
        if (RabbitMediumPvE.CanUse(out act))
        {
            return true;
        }

        if (SequenceAbility(nextGCD, out act))
        {
            return true;
        }

        if (FillerAbilities(nextGCD, out act))
        {
            return true;
        }

        return base.EmergencyAbility(nextGCD, out act);
    }

    private bool SequenceAbility(IAction nextGCD, out IAction? act)
    {
        act = null;
        var s = CurrentStep;

        if (s is not { Kind: StepKind.Ability } || s.Action == null || !NoNinjutsu)
        {
            return false;
        }

        var a = s.Action();

        if (a == KassatsuPvE && nextGCD.IsTheSameTo(false, ActionID.TenPvE, ActionID.ChiPvE, ActionID.JinPvE))
        {
            return false;
        }

        return s.SkipChecks
            ? a.CanUse(out act, skipAoeCheck: true, skipStatusProvideCheck: true)
            : a.CanUse(out act);
    }

    // Filler oGCDs: leftover burst oGCDs while Kunai's Bane is on the target, Kassatsu timed for burst,
    // Bunshin on cooldown (not right before burst), Bhavacakra to avoid overcapping Ninki
    private bool FillerAbilities(IAction nextGCD, out IAction? act)
    {
        act = null;

        if (_state != OpenerState.Done || !InCombat || !NoNinjutsu || IsExecutingMudra || _ninActionAim != null)
        {
            return false;
        }

        if (nextGCD.IsTheSameTo(false, ActionID.TenPvE, ActionID.ChiPvE, ActionID.JinPvE))
        {
            return false;
        }

        // Burst oGCDs that drifted off the window: use them as soon as they come back, while Kunai's Bane is still up
        if (InTrickAttack)
        {
            if (DreamWithinADreamPvE.CanUse(out act))
            {
                return true;
            }

            if (TenriJindoPvE.CanUse(out act))
            {
                return true;
            }

            if (TenChiJinPvE.CanUse(out act))
            {
                return true;
            }

            if (Ninki <= 50 && MeisuiPvE.CanUse(out act))
            {
                return true;
            }
        }

        // Kassatsu timing: use it ~45-50s before Kunai's Bane so the buff overlaps with the burst window
        // Kassatsu has 60s CD and 15s duration, so we want to use it when KB is coming up soon
        bool kunaiApproaching = KunaisBanePvE.EnoughLevel
            && KunaisBanePvE.Cooldown.WillHaveOneCharge(50f);

        if (!HasKassatsu && KassatsuPvE.CanUse(out act))
        {
            // Use Kassatsu if KB is approaching (for burst timing)
            // OR if we're not in a burst window and just want to use it on cooldown
            if (kunaiApproaching || !InTrickAttack)
            {
                return true;
            }
        }

        bool bunshinUp = StatusHelper.PlayerHasStatus(true, StatusID.Bunshin);

        bool kunaiSoon = KunaisBanePvE.EnoughLevel
            && (!KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(8));

        // Dokumori is a 2min CD target debuff (+5% damage taken)
        // Adjust Ninki threshold based on upcoming burst windows
        bool dokuSoon = DokumoriPvE.EnoughLevel
            && (!DokumoriPvE.Cooldown.IsCoolingDown || DokumoriPvE.Cooldown.WillHaveOneCharge(8));

        // Bunshin gives +5 extra Ninki per hit, so spend a bit earlier while it is active
        int threshold = dokuSoon ? 65 : bunshinUp ? 90 : 95;

        if (!kunaiSoon && Ninki >= 50 && BunshinPvE.CanUse(out act))
        {
            return true;
        }

        return Ninki >= threshold && BhavacakraPvE.CanUse(out act);
    }
    #endregion

    #region Ninjutsu Execution
    private bool DoRabbitMedium(out IAction? act)
    {
        act = null;

        if (AdjustId(NinjutsuPvE.ID) == RabbitMediumPvE.ID)
        {
            if (RabbitMediumPvE.CanUse(out act))
            {
                return true;
            }

            ClearNinjutsu("rabbit medium");
        }

        return false;
    }

    private bool DoTenChiJin(out IAction? act)
    {
        act = null;

        if (!HasTenChiJin)
        {
            return false;
        }

        var tenId = AdjustId(TenPvE.ID);
        var chiId = AdjustId(ChiPvE.ID);
        var jinId = AdjustId(JinPvE.ID);

        if (tenId == FumaShurikenPvE_18873.ID
            && !IsLastAction(false, FumaShurikenPvE_18875, FumaShurikenPvE_18873))
        {
            return FumaShurikenPvE_18873.CanUse(out act);
        }

        if (tenId == KatonPvE_18876.ID && !IsLastAction(false, KatonPvE_18876))
        {
            return KatonPvE_18876.CanUse(out act, skipAoeCheck: true);
        }

        if (chiId == RaitonPvE_18877.ID && !IsLastAction(false, RaitonPvE_18877))
        {
            return RaitonPvE_18877.CanUse(out act, skipAoeCheck: true);
        }

        if (jinId == SuitonPvE_18881.ID && !IsLastAction(false, SuitonPvE_18881))
        {
            return SuitonPvE_18881.CanUse(out act, skipAoeCheck: true, skipStatusProvideCheck: true);
        }

        return false;
    }

    private bool DoSuiton(out IAction? act)
    {
        act = null;

        if (_ninActionAim != SuitonPvE)
        {
            return false;
        }

        if (RabbitMediumCurrent)
        {
            ClearNinjutsu("rabbit medium");
            return false;
        }

        if (SuitonCurrent)
        {
            return SuitonPvE.CanUse(out act);
        }

        if (RaitonCurrent)
        {
            return JinPvE_18807.CanUse(out act, usedUp: true);
        }

        if (FumaShurikenCurrent)
        {
            return ChiPvE_18806.CanUse(out act, usedUp: true);
        }

        if (NoActiveNinjutsu)
        {
            return TenPvE.CanUse(out act, usedUp: true);
        }

        return false;
    }

    private bool DoRaiton(out IAction? act)
    {
        act = null;

        if (_ninActionAim != RaitonPvE)
        {
            return false;
        }

        if (RabbitMediumCurrent)
        {
            ClearNinjutsu("rabbit medium");
            return false;
        }

        if (RaitonCurrent)
        {
            return RaitonPvE.CanUse(out act);
        }

        if (FumaShurikenCurrent)
        {
            return ChiPvE_18806.CanUse(out act, usedUp: true);
        }

        if (NoActiveNinjutsu)
        {
            return TenPvE.CanUse(out act, usedUp: true);
        }

        return false;
    }

    private bool DoHyoshoRanryu(out IAction? act)
    {
        act = null;

        if (_ninActionAim != HyoshoRanryuPvE)
        {
            return false;
        }

        if (RabbitMediumCurrent)
        {
            ClearNinjutsu("rabbit medium");
            return false;
        }

        if (HyoshoRanryuCurrent)
        {
            return HyoshoRanryuPvE.CanUse(out act, skipAoeCheck: true);
        }

        if (FumaShurikenCurrent)
        {
            return JinPvE_18807.CanUse(out act, usedUp: true);
        }

        if (NoActiveNinjutsu)
        {
            return ChiPvE_18806.CanUse(out act, usedUp: true);
        }

        return false;
    }
    #endregion

    #region GCD Logic
    protected override bool EmergencyGCD(IAction? nextGCD, out IAction? act)
    {
        act = null;

        if (RabbitMediumPvE.CanUse(out act))
        {
            return true;
        }

        if (DoTenChiJin(out act))
        {
            return true;
        }

        if (DoRabbitMedium(out act))
        {
            return true;
        }

        if (FinishOrphanMudra(out act))
        {
            return true;
        }

        if (_ninActionAim != null)
        {
            if (DoHyoshoRanryu(out act))
            {
                return true;
            }

            if (DoSuiton(out act))
            {
                return true;
            }

            if (DoRaiton(out act))
            {
                return true;
            }
        }

        var s = CurrentStep;

        if (s != null && !IsExecutingMudra)
        {
                && (s.Needs == null || s.Needs()))
            {
                var a = s.Action();

                if (s.SkipChecks
                    ? a.CanUse(out act, skipAoeCheck: true, skipStatusProvideCheck: true)
                    : a.CanUse(out act))
                {
                    return true;
                }
            }
        }

        return base.EmergencyGCD(nextGCD, out act);
    }

    protected override bool GeneralGCD(out IAction? act)
    {
        act = null;

        if (_ninActionAim != null || IsExecutingMudra)
        {
            return base.GeneralGCD(out act);
        }

        var s = CurrentStep;

        if (s != null && NoActiveNinjutsu)
        {
            // An oGCD step holds the filler GCD briefly so the oGCD can weave first
            if (s.Kind == StepKind.Ability && !_cdAtStart
                && (DateTime.UtcNow - _stepStart).TotalSeconds < AbilityHoldSeconds)
            {
                return false;
            }

            if (s.Kind == StepKind.Filler && s.PreferPhantom && PhantomKamaitachiPvE.CanUse(out act))
            {
                return true;
            }
        }

        // Uptime: out of melee range but a target is in range, so queue Raiton
        if (!HasHostilesInRange && HasHostilesInMaxRange && QueueUptimeRaiton())
        {
            return base.GeneralGCD(out act);
        }

        if (PhantomKamaitachiPvE.CanUse(out act))
        {
            return true;
        }

        if (RaijuStacks > 0 && _state != OpenerState.Running && FleetingRaijuPvE.CanUse(out act))
        {
            return true;
        }

        // AoE combo
        if (HakkeMujinsatsuPvE.CanUse(out act))
        {
            return true;
        }

        if (DeathBlossomPvE.CanUse(out act))
        {
            return true;
        }

        // Single target combo: Armor Crush to refill Kazematoi, Aeolian Edge to spend it
        if (Kazematoi == 0)
        {
            if (ArmorCrushPvE.CanUse(out act))
            {
                return true;
            }

            if (AeolianEdgePvE.CanUse(out act))
            {
                return true;
            }
        }
        else
        {
            if (AeolianEdgePvE.CanUse(out act))
            {
                return true;
            }

            if (ArmorCrushPvE.CanUse(out act))
            {
                return true;
            }
        }

        if (GustSlashPvE.CanUse(out act))
        {
            return true;
        }

        if (SpinningEdgePvE.CanUse(out act))
        {
            return true;
        }

        return base.GeneralGCD(out act);
    }
    #endregion
}
