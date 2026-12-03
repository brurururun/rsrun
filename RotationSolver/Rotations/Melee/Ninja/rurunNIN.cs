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
    private bool _ninjutsuDone;
    private string _skipped = "";
    private bool _wasDead;
    private bool _realign;

    private int _gcdCount;
    private float _prevWeaponRemain;
    private DateTime _aimSince = DateTime.UtcNow;
    private DateTime _clearTime = DateTime.MinValue;
    private string _clearReason = "";
    private DateTime? _orphanSince;
    private bool _mudraStarted;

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
        new(StepKind.Ninjutsu, () => SuitonPvE, 12, needs: () => !IsShadowWalking),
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

    // Odd (1m) window: lead GCD > Kunai's Bane > Hyosho > DWaD > Raiton > Raiju > Raiton > Raiju > 2 extra GCDs, Bhava in every weave with Ninki
    private List<Step> BuildOddSteps() => new()
    {
        new(StepKind.Filler, null, 5),
        new(StepKind.Ability, () => KunaisBanePvE, 3, skipChecks: true),
        new(StepKind.Ninjutsu, () => HyoshoRanryuPvE, 12, needs: () => HasKassatsu),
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

    // Even (2m) window: Dokumori + Kunai's Bane > Hyosho > DWaD > Raiton > TCJ > Meisui > Raiju > Zesho > Tenri > Raiton > Raiju x2 > extra GCDs
    private List<Step> BuildEvenSteps() => new()
    {
        new(StepKind.Ability, () => DokumoriPvE, 4, skipChecks: true),
        new(StepKind.Ability, () => KunaisBanePvE, 3, skipChecks: true),
        new(StepKind.Ninjutsu, () => HyoshoRanryuPvE, 12, needs: () => HasKassatsu),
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
        ImGui.Text($"Executing mudra: {IsExecutingMudra} | Mudra started: {_mudraStarted} | Orphan since: {_orphanSince?.ToString("HH:mm:ss") ?? "-"}");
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
            _mudraStarted = false;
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

        _mudraStarted = false;
    }

    // An aim is finished when its mudras were pressed and the ninjutsu state is back to normal,
    // or when its requirement vanished before any mudra started
    private void ClearFinishedNinjutsu()
    {
        if (_ninActionAim == null)
        {
            _mudraStarted = false;
            return;
        }

        if (!NoActiveNinjutsu)
        {
            _mudraStarted = true;
            return;
        }

        if (_mudraStarted)
        {
            _ninjutsuDone = true;
            ClearNinjutsu("mudra done");
            return;
        }

        if (_ninActionAim == SuitonPvE && IsShadowWalking)
        {
            _ninjutsuDone = true;
            ClearNinjutsu("already shadow walker");
            return;
        }

        if (_ninActionAim == HyoshoRanryuPvE && !HasKassatsu)
        {
            _ninjutsuDone = true;
            ClearNinjutsu("no kassatsu");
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

        // Kassatsu active: Hyosho inside Kunai's Bane, or before Kassatsu runs out
        if (HasKassatsu)
        {
            bool expiring = StatusHelper.PlayerWillStatusEndGCD(2, 0, true, StatusID.Kassatsu);

            if ((InTrickAttack || expiring) && HyoshoRanryuPvE.EnoughLevel && !IsLastGCD(false, HyoshoRanryuPvE))
            {
                SetNinjutsu(HyoshoRanryuPvE);
            }

            return;
        }

        // Suiton prep: Kunai's Bane under SuitonPrepWindow seconds away (or ready), no Shadow Walker yet, and a mudra charge available
        bool kunaiNear = KunaisBanePvE.EnoughLevel
            && (!KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(SuitonPrepWindow));

        if (SuitonPvE.EnoughLevel && kunaiNear && !IsShadowWalking && HasTenCharge)
        {
            SetNinjutsu(SuitonPvE);
        }
    }

    private bool QueueUptimeRaiton()
    {
        if (_ninActionAim != null || HasKassatsu || !RaitonPvE.EnoughLevel)
        {
            return false;
        }

        if (TenPvE.Cooldown.CurrentCharges < TenPvE.Cooldown.MaxCharges)
        {
            return false;
        }

        if (RaijuStacks >= 3)
        {
            return false;
        }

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
            if (_ninActionAim != null && NoActiveNinjutsu && !_mudraStarted
                && (DateTime.UtcNow - _aimSince).TotalSeconds > StaleAimSeconds)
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

        // Never skip or time out a ninjutsu step while its mudras are mid-way
        if (s.Kind == StepKind.Ninjutsu && (!NoActiveNinjutsu || IsExecutingMudra))
        {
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
        _ninjutsuDone = false;

        var cur = _steps != null && _step < _steps.Count ? _steps[_step] : null;
        _cdAtStart = cur is { Kind: StepKind.Ability, Action: not null } && OnCooldownForGood(cur.Action());
    }

    private void AdvanceStep()
    {
        _step++;
        ClearNinjutsu("step advance");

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

        if (s.Kind == StepKind.Ninjutsu)
        {
            return _ninjutsuDone || (s.Action != null && IsLastAction(false, s.Action()));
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

    // While an oGCD step waits, offer the next planned GCD (if it completes by action) so RSR can weave properly
    private bool PeekNextGcd(out IAction? act)
    {
        act = null;

        if (_steps == null || _step + 1 >= _steps.Count)
        {
            return false;
        }

        var next = _steps[_step + 1];

        if (next.Kind == StepKind.Gcd && next.Action != null && !next.SpendsRaiju)
        {
            return next.Action().CanUse(out act);
        }

        return false;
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

    // Filler oGCDs: leftover burst oGCDs while Kunai's Bane is on the target, Kassatsu under Shadow Walker,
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

        // Kassatsu only under Shadow Walker, so a Suiton can't burn it
        if (!HasKassatsu && IsShadowWalking && KassatsuPvE.CanUse(out act))
        {
            return true;
        }

        bool bunshinUp = StatusHelper.PlayerHasStatus(true, StatusID.Bunshin);

        bool kunaiSoon = KunaisBanePvE.EnoughLevel
            && (!KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(8));

        // Dokumori gives +40 Ninki, so get under 60 before it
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
            if (s.Kind == StepKind.Gcd && s.Action != null && s.Action().CanUse(out act))
            {
                return true;
            }

            if (s.Kind == StepKind.Filler)
            {
                if (s.PreferPhantom && PhantomKamaitachiPvE.CanUse(out act))
                {
                    return true;
                }

                if (SingleTargetCombo(out act))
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

        if (IsExecutingMudra)
        {
            return base.GeneralGCD(out act);
        }

        double stepAge = (DateTime.UtcNow - _stepStart).TotalSeconds;

        // An oGCD step waits: offer the next planned GCD so RSR can weave, otherwise hold briefly
        if (CurrentStep is { Kind: StepKind.Ability } && stepAge < AbilityHoldSeconds)
        {
            return PeekNextGcd(out act);
        }

        // Hold the filler briefly while a sequence GCD/ninjutsu step waits to become usable
        if (CurrentStep is { Kind: StepKind.Gcd or StepKind.Ninjutsu or StepKind.TenChiJin or StepKind.Filler }
            && stepAge < 3.5)
        {
            return false;
        }

        if (FleetingRaijuPvE.CanUse(out act))
        {
            return true;
        }

        if (SingleTargetCombo(out act))
        {
            return true;
        }

        // Out of melee: Phantom Kamaitachi > Raiton (if charges are full) > Throwing Dagger
        if (PhantomKamaitachiPvE.CanUse(out act))
        {
            return true;
        }

        if (QueueUptimeRaiton())
        {
            return false;
        }

        if (ThrowingDaggerPvE.CanUse(out act))
        {
            return true;
        }

        return base.GeneralGCD(out act);
    }

    private bool SingleTargetCombo(out IAction? act)
    {
        act = null;

        if (ComboFinisher(out act))
        {
            return true;
        }

        if (GustSlashPvE.EnoughLevel && GustSlashPvE.CanUse(out act))
        {
            return true;
        }

        return SpinningEdgePvE.CanUse(out act);
    }

    // Build Kazematoi with Armor Crush (extra before burst so Aeolian Edge fits in Kunai's Bane), preferring the right positional
    private bool ComboFinisher(out IAction? act)
    {
        act = null;

        bool approaching = KunaisBanePvE.EnoughLevel
            && (!KunaisBanePvE.Cooldown.IsCoolingDown || KunaisBanePvE.Cooldown.WillHaveOneCharge(25));

        int want = _state != OpenerState.Running && approaching ? 2 : 1;
        bool wantBuild = ArmorCrushPvE.EnoughLevel && Kazematoi < want && Kazematoi <= 3;

        if (!ArmorCrushPvE.EnoughLevel)
        {
            return AeolianEdgePvE.EnoughLevel && AeolianEdgePvE.CanUse(out act);
        }

        var aeTarget = AeolianEdgePvE.Target.Target;
        var acTarget = ArmorCrushPvE.Target.Target;
        bool aeRear = aeTarget != null && CanHitPositional(EnemyPositional.Rear, aeTarget);
        bool acFlank = acTarget != null && CanHitPositional(EnemyPositional.Flank, acTarget);

        // No Kazematoi: always build
        if (Kazematoi == 0 && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        // Prefer the finisher whose positional we are on
        if (wantBuild && acFlank && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        if (Kazematoi > 0 && aeRear && AeolianEdgePvE.CanUse(out act))
        {
            return true;
        }

        if (Kazematoi < 4 && acFlank && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        // Not on either positional: still take the finisher we want
        if (wantBuild && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        if (Kazematoi > 0 && AeolianEdgePvE.CanUse(out act))
        {
            return true;
        }

        return Kazematoi < 4 && ArmorCrushPvE.CanUse(out act);
    }
    #endregion
}
