namespace RotationSolver.Rotations.Melee.Ninja;

[Rotation("rurunNIN", CombatType.PvE, GameVersion = "7.58", RotationType = RotationType.Reborn, Description =
"Personal Ninja rotation. Single-target combo filler with Kazematoi management.")]
[SourceCode(Path = "main/Rotations/Melee/Ninja/rurunNIN.cs")]
public sealed class rurunNIN : NinjaRotation
{
    protected override bool GeneralGCD(out IAction? act)
    {
        act = null;

        // Don't interrupt an active mudra sequence
        if (IsExecutingMudra)
        {
            return base.GeneralGCD(out act);
        }

        // Single-target 1-2-3
        if (SingleTargetCombo(out act))
        {
            return true;
        }

        // Out of melee range: keep the GCD rolling
        if (ThrowingDaggerPvE.CanUse(out act))
        {
            return true;
        }

        return base.GeneralGCD(out act);
    }

    private bool SingleTargetCombo(out IAction? act)
    {
        act = null;

        // Step 3: finisher
        if (ComboFinisher(out act))
        {
            return true;
        }

        // Step 2: Gust Slash
        if (GustSlashPvE.EnoughLevel && GustSlashPvE.CanUse(out act))
        {
            return true;
        }

        // Step 1: Spinning Edge
        return SpinningEdgePvE.CanUse(out act);
    }

    private bool ComboFinisher(out IAction? act)
    {
        act = null;

        // Armor Crush (lv 54) builds 2 Kazematoi; only build when empty so we never overcap
        bool shouldBuild = ArmorCrushPvE.EnoughLevel && Kazematoi == 0;

        if (shouldBuild && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        // Aeolian Edge (lv 26) spends a stack, or is the only finisher below level 54
        return AeolianEdgePvE.EnoughLevel && AeolianEdgePvE.CanUse(out act);
    }
}
