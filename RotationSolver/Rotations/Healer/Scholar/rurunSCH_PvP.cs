using System.Numerics;

namespace RotationSolver.Rotations.Healer.Scholar;

[Rotation("rurunSCH PvP", CombatType.PvP, GameVersion = "7.58", RotationType = RotationType.Reborn, Description =
"Personal Scholar PvP rotation. Biolysis on the best enemy cluster, Deployment Tactics only to spread Biolysis, Expedient held for Biolysis, no Adloquium under Recitation.")]
[SourceCode(Path = "main/Rotations/Healer/Scholar/rurunSCH_PvP.cs")]
public sealed class rurunSCH_PvP : ScholarRotation
{
    #region Configurations
    [RotationConfig(CombatType.PvP, Name = "Use Expedient to buff Biolysis (and hold Biolysis for it)")]
    public bool UseExpedientForBiolysis { get; set; } = true;

    [RotationConfig(CombatType.PvP, Name = "Don't cast Adloquium while Recitation is active (keep it for Biolysis)")]
    public bool KeepRecitationForBiolysis { get; set; } = true;
    #endregion

    #region Biolysis targeting
    private const float BiolysisRange = 25f;
    private const float DeploymentRange = 30f;
    private const float SpreadRadius = 15f;

    // Biolysis is only worth casting if at least this many enemies (including the target) would carry it after the spread.
    // 3 means it is skipped when only 2 enemies are around. Set to 1 for duels.
    private const int MinBiolysisCluster = 3;

    // Deployment Tactics needs at least this many enemies near the target who do not have my Biolysis yet
    private const int MinSpreadTargets = 1;

    private static IBattleChara? _bestBiolysisTarget;
    private static int _bestBiolysisScore;
    private static IBattleChara? _bestSpreadTarget;
    private static int _bestSpreadScore;
    private static long _targetStamp;

    private static bool HasRecitationPvP => StatusHelper.PlayerHasStatus(true, StatusID.Recitation_3094);

    // Enemies without my Biolysis within the spread radius of this enemy (the enemy itself counts if it lacks it)
    private static int EnemiesLackingBiolysisAround(IGameObject center)
    {
        int count = 0;

        foreach (var other in DataCenter.AllHostileTargets)
        {
            if (other != null
                && !other.HasStatus(true, StatusID.Biolysis_3089)
                && Vector3.Distance(other.Position, center.Position) <= SpreadRadius)
            {
                count++;
            }
        }

        return count;
    }

    // Recomputed at most every 100ms: the best cluster for a new Biolysis, and the best enemy to spread from
    private static void RefreshBiolysisTargets()
    {
        long now = Environment.TickCount64;

        if (now - _targetStamp < 100)
        {
            return;
        }

        _targetStamp = now;
        _bestBiolysisTarget = null;
        _bestBiolysisScore = 0;
        _bestSpreadTarget = null;
        _bestSpreadScore = 0;

        float bestBiolysisDistance = float.MaxValue;
        float bestSpreadDistance = float.MaxValue;

        foreach (var c in DataCenter.AllHostileTargets)
        {
            if (c == null)
            {
                continue;
            }

            float distance = c.DistanceToPlayer();
            bool hasMine = c.HasStatus(true, StatusID.Biolysis_3089);

            if (!hasMine && distance <= BiolysisRange)
            {
                int score = EnemiesLackingBiolysisAround(c);

                if (score > _bestBiolysisScore || (score == _bestBiolysisScore && distance < bestBiolysisDistance))
                {
                    _bestBiolysisTarget = c;
                    _bestBiolysisScore = score;
                    bestBiolysisDistance = distance;
                }
            }

            if (hasMine && distance <= DeploymentRange)
            {
                int score = EnemiesLackingBiolysisAround(c);

                if (score > _bestSpreadScore || (score == _bestSpreadScore && distance < bestSpreadDistance))
                {
                    _bestSpreadTarget = c;
                    _bestSpreadScore = score;
                    bestSpreadDistance = distance;
                }
            }
        }
    }

    private static bool IsBestBiolysisTarget(IBattleChara t)
    {
        RefreshBiolysisTargets();

        return _bestBiolysisTarget != null
            && _bestBiolysisScore >= MinBiolysisCluster
            && t.GameObjectId == _bestBiolysisTarget.GameObjectId;
    }

    private static bool IsBestSpreadTarget(IBattleChara t)
    {
        RefreshBiolysisTargets();

        return _bestSpreadTarget != null
            && _bestSpreadScore >= MinSpreadTargets
            && t.GameObjectId == _bestSpreadTarget.GameObjectId;
    }

    // True when there is an enemy worth casting Biolysis on right now
    private static bool BiolysisHasWorthwhileTarget()
    {
        RefreshBiolysisTargets();
        return _bestBiolysisTarget != null && _bestBiolysisScore >= MinBiolysisCluster;
    }
    #endregion

    #region oGCDs
    protected override bool EmergencyAbility(IAction nextGCD, out IAction? action)
    {
        if (ChainStratagemPvP.CanUse(out action) && Target.HasStatus(false, StatusID.Guard))
        {
            return true;
        }

        return base.EmergencyAbility(nextGCD, out action);
    }

    protected override bool AttackAbility(IAction nextGCD, out IAction? action)
    {
        if (DiabrosisPvP.CanUse(out action))
        {
            return true;
        }

        if (UseExpedientForBiolysis)
        {
            // Expedient's Recitation is only used for Biolysis: press it just before a worthwhile Biolysis,
            // and never while Recitation is already up (from Expedient or from Seraphism)
            bool biolysisReadySoon = !BiolysisPvP.Cooldown.IsCoolingDown
                || BiolysisPvP.Cooldown.WillHaveOneCharge(2.5f);

            if (!HasRecitationPvP
                && biolysisReadySoon
                && BiolysisHasWorthwhileTarget()
                && ExpedientPvP.CanUse(out action, usedUp: true))
            {
                return true;
            }
        }
        else if (ExpedientPvP.CanUse(out action, usedUp: true))
        {
            return true;
        }

        // Deployment Tactics is only for spreading Biolysis to enemies who don't have it yet
        if (!IsLastAction(false, DeploymentTacticsPvP))
        {
            if (DeploymentTacticsPvP.CanUse(out action, usedUp: true, targetFilter: IsBestSpreadTarget))
            {
                return true;
            }
        }

        return base.AttackAbility(nextGCD, out action);
    }

    protected override bool HealAreaAbility(IAction nextGCD, out IAction? action)
    {
        if (SummonSeraphPvP.CanUse(out action, usedUp: true))
        {
            return true;
        }

        return base.HealAreaAbility(nextGCD, out action);
    }
    #endregion

    #region GCDs
    protected override bool DefenseSingleGCD(out IAction? action)
    {
        if (StoneskinIiPvP.CanUse(out action, usedUp: true))
        {
            return true;
        }

        return base.DefenseSingleGCD(out action);
    }

    protected override bool HealSingleGCD(out IAction? action)
    {
        if (HaelanPvP.CanUse(out action))
        {
            return true;
        }

        // Keep Recitation for Biolysis: no Adloquium while it is active
        if (!(KeepRecitationForBiolysis && HasRecitationPvP)
            && AdloquiumPvP.CanUse(out action, usedUp: true))
        {
            return true;
        }

        return base.HealSingleGCD(out action);
    }

    protected override bool GeneralGCD(out IAction? action)
    {
        if (BiolysisPvP.CanUse(out action, targetFilter: IsBestBiolysisTarget))
        {
            // Wait a GCD if Expedient is about to be pressed, so the DoT snapshots Recitation
            bool expedientSoon = UseExpedientForBiolysis
                && (ExpedientPvP.CanUse(out _, usedUp: true)
                    || (ExpedientPvP.Cooldown.IsCoolingDown && ExpedientPvP.Cooldown.WillHaveOneCharge(3f)));

            // With the Expedient option off, keep the default: Biolysis only under Recitation
            bool allowed = HasRecitationPvP || (UseExpedientForBiolysis && !expedientSoon);

            if (allowed)
            {
                return true;
            }
        }

        if (AccessionPvP.CanUse(out action))
        {
            return true;
        }

        if (SeraphicHaloPvP.CanUse(out action))
        {
            return true;
        }

        if (BroilIvPvP.CanUse(out action))
        {
            return true;
        }

        return base.GeneralGCD(out action);
    }
    #endregion
}
