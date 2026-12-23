// ---------------------------------------------------------------
//  Quest Case sorts like the stash
//
//  Both sort buttons (the game window's and the one from the
//  Sortierknopf mod) go through the same game routine
//  ItemManipulator.Sort. The "stash sorting" does NOT come from the game
//  but from the mod StashManagementHelper (Markosz). It hooks into
//  Sort, ItemSorter.Sort and Grid.FindFreeSpace and only enables its
//  own order (container size, grid size, type), stacking,
//  folding and rotating for the best fit if
//  two checks in StashManagementHelper.Helpers.ItemManager say
//  yes:
//
//    IsItemInStash(sortedItem)  - the container is in the stash
//                                 (otherwise only with "Sort other
//                                 containers", which is off)
//    IsStashGrid(grid)          - grid.ID == "hideout", i.e. only the
//                                 stash grid itself
//
//  The Quest Case sits in the secure container (equipment), its
//  grid is called "main" - both checks said no, it got the
//  bare game sorting. Here they say yes for the Quest Case.
//  If StashManagementHelper is missing, nothing happens.
// ---------------------------------------------------------------
using System;
using System.Reflection;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Patching;

namespace AufgabenGepaeck
{
	internal static class QuestCaseSortieren
	{
		internal const string HelferGuid = "com.markosz.stashmanagementhelper";

		public static void Anmelden()
		{
			Type helfer = AccessTools.TypeByName("StashManagementHelper.Helpers.ItemManager");
			if (helfer == null)
			{
				MainPlugin.Log.LogInfo("[Aufgaben-Gepaeck] StashManagementHelper not loaded - the Quest Case uses the game's sorting.");
				return;
			}
			MethodInfo imLager = AccessTools.Method(helfer, "IsItemInStash", new Type[1] { typeof(Item) });
			MethodInfo lagerRaster = AccessTools.Method(helfer, "IsStashGrid", new Type[1] { typeof(EFT.InventoryLogic.Grid) });
			if (imLager == null || lagerRaster == null)
			{
				MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] StashManagementHelper has changed (IsItemInStash/IsStashGrid missing) - the Quest Case uses the game's sorting.");
				return;
			}
			ImLagerPatch.Ziel = imLager;
			new ImLagerPatch().Enable();
			LagerRasterPatch.Ziel = lagerRaster;
			new LagerRasterPatch().Enable();
			MainPlugin.Log.LogInfo("[Aufgaben-Gepaeck] Quest Case is sorted like the stash (StashManagementHelper).");
		}

		private class ImLagerPatch : ModulePatch
		{
			internal static MethodInfo Ziel;

			protected override MethodBase GetTargetMethod()
			{
				return Ziel;
			}

			[PatchPostfix]
			private static void Danach(Item item, ref bool __result)
			{
				NachImLager(item, ref __result);
			}
		}

		private class LagerRasterPatch : ModulePatch
		{
			internal static MethodInfo Ziel;

			protected override MethodBase GetTargetMethod()
			{
				return Ziel;
			}

			[PatchPostfix]
			private static void Danach(EFT.InventoryLogic.Grid grid, ref bool __result)
			{
				NachLagerRaster(grid, ref __result);
			}
		}

		private static void NachImLager(Item item, ref bool __result)
		{
			if (!__result && MainPlugin.QuestCaseWieLager.Value && item != null && item.StringTemplateId == QuestCaseFenster.KofferId)
			{
				__result = true;
			}
		}

		private static void NachLagerRaster(EFT.InventoryLogic.Grid grid, ref bool __result)
		{
			if (!__result && MainPlugin.QuestCaseWieLager.Value && grid?.ParentItem != null && grid.ParentItem.StringTemplateId == QuestCaseFenster.KofferId)
			{
				__result = true;
			}
		}
	}
}
