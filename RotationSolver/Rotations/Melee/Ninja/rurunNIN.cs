namespace RotationSolver.Rotations.Melee.Ninja;

[Rotation("rurunNIN", CombatType.PvE, GameVersion = "7.58", RotationType = RotationType.Reborn, Description =
"Personal Ninja rotation. Currently runs the Spinning Edge, Gust Slash, Aeolian Edge/Armor Crush combo with Kazematoi management.")]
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

        // Combo finisher: pick Armor Crush or Aeolian Edge based on Kazematoi
        if (ComboFinisher(out act))
        {
            return true;
        }

        // Combo step 2, then step 1
        if (GustSlashPvE.CanUse(out act))
        {
            return true;
        }

        if (SpinningEdgePvE.CanUse(out act))
        {
            return true;
        }

        // Out of melee range: keep GCD rolling
        if (ThrowingDaggerPvE.CanUse(out act))
        {
            return true;
        }

        return base.GeneralGCD(out act);
    }

    private bool ComboFinisher(out IAction? act)
    {
        act = null;

        bool hasArmorCrush = ArmorCrushPvE.EnoughLevel;

        // Armor Crush grants 2 stacks, so only use it with room for both
        bool wantArmorCrush = hasArmorCrush && Kazematoi <= 3 && Kazematoi == 0;

        if (wantArmorCrush && ArmorCrushPvE.CanUse(out act))
        {
            return true;
        }

        // Spend a stack (or just use it as the only finisher at low level)
        return AeolianEdgePvE.CanUse(out act);
    }
}
