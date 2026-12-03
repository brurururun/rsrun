namespace RotationSolver.Rotations.Melee.Ninja;

[Rotation("rurunNIN", CombatType.PvE, GameVersion = "7.58", RotationType = RotationType.Custom)]
[SourceCode(Path = "main/Rotations/Melee/Ninja/rurunNIN.cs")]
public sealed class rurunNIN : NinjaRotation
{
	protected override bool GeneralGCD(out IAction? act)
	{
		// Avoid interrupting active mudra execution while we build out ninjutsu later
		if (IsExecutingMudra)
		{
			return base.GeneralGCD(out act);
		}

		// Step 3: Spend Kazematoi on Aeolian Edge if we have at least 1 stack (or if Armor Crush isn't unlocked yet)
		if (AeolianEdgePvE.EnoughLevel)
		{
			if (!ArmorCrushPvE.EnoughLevel)
			{
				if (AeolianEdgePvE.CanUse(out act))
				{
					return true;
				}
			}
			else if (Kazematoi > 0 && AeolianEdgePvE.CanUse(out act))
			{
				return true;
			}

			// Otherwise build Kazematoi with Armor Crush (avoiding overcapping past 5 stacks)
			if (Kazematoi < 5 && ArmorCrushPvE.CanUse(out act))
			{
				return true;
			}
		}

		// Step 2: Combo follow-up from Spinning Edge
		if (GustSlashPvE.CanUse(out act))
		{
			return true;
		}

		// Step 1: Base combo starter
		if (SpinningEdgePvE.CanUse(out act))
		{
			return true;
		}

		return base.GeneralGCD(out act);
	}
}
