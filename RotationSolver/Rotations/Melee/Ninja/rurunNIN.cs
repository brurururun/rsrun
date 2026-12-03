namespace RotationSolver.Rotations.Melee.Ninja;

[Rotation("rurunNIN", CombatType.PvE, GameVersion = "7.58", RotationType = RotationType.Reborn, Description =
"Personal Ninja rotation. Buff Rush opener (no countdown needed) plus single-target combo filler.")]
[SourceCode(Path = "main/Rotations/Melee/Ninja/rurunNIN.cs")]
public sealed class rurunNIN : NinjaRotation
{
    #region Config
    [RotationConfig(CombatType.PvE, Name = "Use Buff Rush opener when combat starts")]
    public bool UseBuffRush { get; set; } = true;

    [RotationConfig(CombatType.PvE, Name = "Buff Rush: use Forked Raiju instead of Fleeting Raiju")]
    public bool BuffRushForked { get; set; } = false;
    #endregion

    #region Opener Definition
    private enum StepKind { Ninjutsu, Gcd, Ability, TenChiJin }
    private enum OpenerState { Waiting, Running, Done }

    private sealed class Step
    {
        public StepKind Kind { get; }
        public Func<IBaseAction> Action { get; }
        public double Timeout { get; }
        public bool SpendsNinki { get; }
        public bool SpendsRaiju { get; }
        public bool SkipChecks { get; }

        public Step(StepKind kind, Func<IBaseAction> action, double timeout,
            bool spendsNinki = false, bool spendsRaiju = false, bool skipChecks = false)
        {
            Kind = kind;
            Action = action;
            Timeout = timeout;
            SpendsNinki = spendsNinki;
            SpendsRaiju = spendsRaiju;
            SkipChecks = skipChecks;
        }
    }

    private OpenerState _state = OpenerState.Waiting;
    private List<Step>? _steps;
    private int _step;
    private DateTime _stepStart = DateTime.UtcNow;
    private int _ninkiAtStep;
    private int _raijuAtStep;
    private string _skipped = "";

    // Forked Raiju only when RSR allows it right now; otherwise Fleeting Raiju
    private IBaseAction RaijuAction =>
        BuffRushForked && ForkedRaijuPvE.CanUse(out _) ? ForkedRaijuPvE : FleetingRaijuPvE;

    // Buff Rush: Suiton > Kassatsu > SE > Dokumori > GS > Bunshin + Kunai's Bane > Hyosho > DWaD > Raiton
    // > TCJ (Fuma/Raiton/Suiton) > Meisui > Raiju > Bhava/Zesho + Tenri > Raiton > Raiju x2 > Phantom > AC > Bhava
    private List<Step> BuildSteps() => new()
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
        ImGui.Text($"Opener: {_state}, step {_step}/{_steps?.Count ?? 0}");
        ImGui.Text($"Skipped steps: {_skipped}");
        ImGui.Text($"Ninjutsu aim: {_ninActionAim}");
        ImGui.Text($"Ninjutsu ID: {AdjustId(ActionID.NinjutsuPvE)}");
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
        }
    }

    private void ClearNinjutsu()
    {
        if (_ninActionAim != null)
        {
            _lastNinActionAim = _ninActionAim;
            _ninActionAim = null;
        }
    }

    private void ClearFinishedNinjutsu()
    {
        if (IsLastAction(false, FumaShurikenPvE, KatonPvE, RaitonPvE, HyotonPvE, DotonPvE, SuitonPvE)
            || (IsShadowWalking && _ninActionAim == SuitonPvE)
            || (_ninActionAim == HyoshoRanryuPvE && IsLastGCD(false, HyoshoRanryuPvE))
            || (_ninActionAim == HyoshoRanryuPvE && !HasKassatsu))
        {
            ClearNinjutsu();
        }
    }
    #endregion

    #region Opener Control
    protected override void OnFrameUpdate()
    {
        if (IsInCountdown)
        {
            return;
        }

        if (!InCombat)
        {
            _state = OpenerState.Waiting;
            _step = 0;
            ClearNinjutsu();
            return;
        }

        ClearFinishedNinjutsu();
        UpdateOpener();
    }

    private void UpdateOpener()
    {
        if (_state == OpenerState.Waiting)
        {
            bool canOpen = UseBuffRush && TenriJindoPvE.EnoughLevel && KunaisBanePvE.EnoughLevel;

            if (canOpen && CombatElapsedLess(5))
            {
                _steps ??= BuildSteps();
                _state = OpenerState.Running;
                _step = 0;
                _skipped = "";
                StartStep();
            }
            else
            {
                _state = OpenerState.Done;
            }

            return;
        }

        if (_state != OpenerState.Running || _steps == null)
        {
            return;
        }

        var s = _steps[_step];
        bool timedOut = (DateTime.UtcNow - _stepStart).TotalSeconds > s.Timeout;
        bool complete = IsStepComplete(s);

        if (!complete && timedOut)
        {
            _skipped += $"[{_step}] {s.Action()} ";
        }

        if (complete || timedOut)
        {
            AdvanceStep();
            return;
        }

        if (s.Kind == StepKind.Ninjutsu && _ninActionAim == null)
        {
            SetNinjutsu(s.Action());
        }
    }

    private void StartStep()
    {
        _stepStart = DateTime.UtcNow;
        _ninkiAtStep = Ninki;
        _raijuAtStep = StatusHelper.PlayerStatusStack(true, StatusID.RaijuReady);
    }

    private void AdvanceStep()
    {
        _step++;
        ClearNinjutsu();

        if (_steps == null || _step >= _steps.Count)
        {
            _state = OpenerState.Done;
            return;
        }

        StartStep();
    }

    private bool IsStepComplete(Step s)
    {
        double age = (DateTime.UtcNow - _stepStart).TotalSeconds;

        if (s.Kind == StepKind.TenChiJin)
        {
            return IsLastAction(false, SuitonPvE_18881) || (age > 1.5 && !HasTenChiJin);
        }

        if (s.SpendsNinki)
        {
            return Ninki < _ninkiAtStep;
        }

        if (s.SpendsRaiju)
        {
            return StatusHelper.PlayerStatusStack(true, StatusID.RaijuReady) < _raijuAtStep;
        }

        return IsLastAction(false, s.Action());
    }
    #endregion

    #region oGCD Logic
    protected override bool EmergencyAbility(IAction nextGCD, out IAction? act)
    {
        if (RabbitMediumPvE.CanUse(out act))
        {
            return true;
        }

        if (OpenerAbility(nextGCD, out act))
        {
            return true;
        }

        return base.EmergencyAbility(nextGCD, out act);
    }

    private bool OpenerAbility(IAction nextGCD, out IAction? act)
    {
        act = null;
        var s = CurrentStep;

        if (s is not { Kind: StepKind.Ability } || !NoNinjutsu)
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

            ClearNinjutsu();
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
            ClearNinjutsu();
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
            ClearNinjutsu();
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
            ClearNinjutsu();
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

        if (s is { Kind: StepKind.Gcd } && !IsExecutingMudra && s.Action().CanUse(out act))
        {
            return true;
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

        // While the opener waits on an oGCD, don't burn a filler GCD and break the sequence
        if (CurrentStep is { Kind: StepKind.Ability })
        {
            return false;
        }

        if (SingleTargetCombo(out act))
        {
            return true;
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

    private bool ComboFinisher(out IAction? act)
    {
        act = null;

        bool shouldBuild = ArmorCrushPvE.EnoughLevel && Kazematoi == 0;

        if (shouldBuild && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        return AeolianEdgePvE.EnoughLevel && AeolianEdgePvE.CanUse(out act);
    }
    #endregion
}
