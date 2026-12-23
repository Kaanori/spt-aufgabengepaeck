// ---------------------------------------------------------------
//  Tidy up the Quest Case after the raid
//
//  Back in the menu after a real raid (not hideout, not
//  transit), the contents of the Quest Case are gone through:
//
//   - The game's quest items (quest marker) stay,
//     as do pinned/locked items.
//   - Whatever active quests still require (hand over, leave, markers -
//     on every map, only the open remainder) stays in exactly
//     that quantity. Surplus pieces of a stack are split
//     off. "Found in raid only" counts only found pieces.
//   - Keys don't belong in the Quest Case: they go into the
//     KM Case (Keymaster) if it is in the secure container and
//     has room, otherwise into the stash.
//   - Everything else goes into the stash.
//
//  Trigger as in Keymaster and EinsatzortAufgaben:
//  TarkovApplication.OnGameEnd remembers the raid,
//  ComebackToMainMenu then tidies up. The game finds the slots
//  (TryFindLocationForItem), ItemManipulator builds the operations and
//  TryRunNetworkTransaction executes them - like any manual drag.
// ---------------------------------------------------------------
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using HarmonyLib;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;

namespace AufgabenGepaeck
{
	internal static class Aufraeumer
	{
		private static string _endeAuf;

		public static void Anmelden()
		{
			// SPT 5.0 has two OnGameEnd overloads; the patch targets the one with
			// the profile id, which is the method 4.1 had. Enable() throws if a
			// target is gone.
			new RaidendePatch().Enable();
			new MenuePatch().Enable();
		}

		private class RaidendePatch : ModulePatch
		{
			protected override MethodBase GetTargetMethod()
			{
				return AccessTools.Method(typeof(TarkovApplication), nameof(TarkovApplication.OnGameEnd), new[]
					{
						typeof(string), typeof(Profile), typeof(JsonType.LocationSettings.Location),
						typeof(Result<ExitStatus, Il2CppSystem.TimeSpan, EFT.Utilities.ClientMetrics>), typeof(bool)
					});
			}

			[PatchPrefix]
			private static void Vorher(TarkovApplication __instance, JsonType.LocationSettings.Location location)
			{
				try
				{
					string id = location?.Id;
					bool transit = __instance.TransitionStatus?.InTransition ?? false;
					_endeAuf = (string.IsNullOrEmpty(id) || id == "hideout" || transit) ? null : id;
				}
				catch (Exception ex)
				{
					_endeAuf = null;
					MainPlugin.Log.LogError("[Aufgaben-Gepaeck] Raid end: " + ex.Message);
				}
			}
		}

		private class MenuePatch : ModulePatch
		{
			protected override MethodBase GetTargetMethod()
			{
				return AccessTools.Method(typeof(TarkovApplication), nameof(TarkovApplication.ComebackToMainMenu));
			}

			[PatchPostfix]
			private static void Danach(Il2CppSystem.Threading.Tasks.Task __result)
			{
				string ende = _endeAuf;
				_endeAuf = null;
				if (ende == null || __result == null || !MainPlugin.QuestCaseAufraeumen.Value)
				{
					return;
				}
				_ = NachDemMenue(__result.AsManaged(), ende);
			}
		}

		private static async Task NachDemMenue(Task menue, string ende)
		{
			try
			{
				await menue;
			}
			catch
			{
				return; // Menu not reached cleanly - don't touch anything
			}
			await Aufraeumen(ende);
		}

		private static async Task Aufraeumen(string ende)
		{
			try
			{
				if (!TarkovApplication.Exist(out TarkovApplication app))
				{
					return;
				}
				// Right after the raid the menu inventory has no stash yet
				// (as with Keymaster: wait up to 10 s).
				InventoryController steuerung = app._menuOperation?.InventoryController;
				for (int i = 0; i < 50 && steuerung?.Inventory?.Stash == null; i++)
				{
					await Task.Delay(200);
					steuerung = app._menuOperation?.InventoryController;
				}
				if (steuerung?.Inventory?.Stash == null)
				{
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up: no stash in the menu - nothing moved.");
					return;
				}
				CompoundItem koffer = Einpacker.QuestCaseSuchen(steuerung.Inventory.Equipment);
				if (koffer?.Grids == null)
				{
					return;
				}
				// Without a quest list we don't know what is needed - better
				// not to touch anything then.
				if (!Aufgabendaten.Laden(BepInEx.Paths.GameRootPath, MainPlugin.DatenbankPfad.Value))
				{
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up skipped: " + Aufgabendaten.Meldung);
					return;
				}
				Profile profil = app.Session?.Profile;
				if (profil?.QuestsData == null)
				{
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up skipped: no profile with quests.");
					return;
				}
				Bericht b = await Raeumen(steuerung, koffer, Aufgabendaten.OffeneAnforderungen(profil));
				if (b.Leer)
				{
					return;
				}
				string zeile = b.Text();
				MainPlugin.Log.LogInfo("[Aufgaben-Gepaeck] Quest Case after " + ende + ": " + zeile);
				if (MainPlugin.MeldungAnzeigen.Value)
				{
					if (b.KeinPlatz > 0)
					{
						NotificationManager.DisplayWarningNotification("Quest Case: " + zeile, ENotificationDurationType.Long);
					}
					else
					{
						NotificationManager.DisplayMessageNotification("Quest Case: " + zeile, ENotificationDurationType.Long, ENotificationIconType.Default, null);
					}
				}
				var gesendet = await app.Session.FlushOperationQueue().AsManaged();
				if (!gesendet.Succeed)
				{
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up: the server did not confirm: " + gesendet.Error);
				}
			}
			catch (Exception ex)
			{
				MainPlugin.Log.LogError("[Aufgaben-Gepaeck] Clean-up failed: " + ex);
			}
		}

		private sealed class Bericht
		{
			public int InsVersteck;

			public int InDenKmCase;

			public int Behalten;

			public int KeinPlatz;

			public bool Leer => InsVersteck + InDenKmCase + KeinPlatz == 0;

			public string Text()
			{
				string t = InsVersteck + " items moved to stash, " + Behalten + " kept";
				if (InDenKmCase > 0)
				{
					t += ", " + InDenKmCase + " keys into the KM Case";
				}
				if (KeinPlatz > 0)
				{
					t += ", " + KeinPlatz + " stayed (no room in stash)";
				}
				return t + ".";
			}
		}

		/// <summary>How many pieces of this item the open
		/// requirements still need; subtracts them from the
		/// requirements in the process (each piece covers only one).</summary>
		private static int Gebraucht(Item gegenstand, List<Anforderung> offen)
		{
			int stueck = Math.Max(1, gegenstand.StackObjectsCount);
			string tpl = gegenstand.StringTemplateId;
			bool gefunden = gegenstand.MarkedAsSpawnedInSession;
			int behalten = 0;
			foreach (Anforderung a in offen)
			{
				if (behalten >= stueck)
				{
					break;
				}
				if (a.Anzahl <= 0 || !a.Ziele.Contains(tpl) || (a.NurGefunden && !gefunden))
				{
					continue;
				}
				int nimm = Math.Min(a.Anzahl, stueck - behalten);
				a.Anzahl -= nimm;
				behalten += nimm;
			}
			return behalten;
		}

		private static async Task<Bericht> Raeumen(InventoryController steuerung, CompoundItem koffer, List<Anforderung> offen)
		{
			Bericht b = new Bericht();
			Inventory inv = steuerung.Inventory;
			CompoundItem km = Einpacker.ImSicherheitsbehaelterSuchen(inv.Equipment, Einpacker.KmCaseId);
			// Serve "found only" requirements first, and for that hand out the
			// pieces not found in raid first: those can only cover
			// requirements without this condition.
			offen = offen.OrderByDescending(a => a.NurGefunden).ToList();
			// Take a fixed list before moving anything - otherwise the
			// collection changes while being enumerated.
			List<Item> inhalt = koffer.Grids.Where(g => g != null).SelectMany(g => g.Items.ToManagedList()).Where(i => i != null)
				.OrderBy(i => i.MarkedAsSpawnedInSession).ToList();
			foreach (Item it in inhalt)
			{
				// Other helpers run between two operations (EinsatzortAufgaben
				// puts its items back, Keymaster its keys): whatever
				// is no longer in the Quest Case, we leave alone.
				if (it.Parent?.Container?.ParentItem != koffer)
				{
					continue;
				}
				int stueck = Math.Max(1, it.StackObjectsCount);
				if (it.QuestItem || it.PinLockState != EItemPinLockState.Free)
				{
					b.Behalten++;
					continue;
				}
				bool schluessel = Einpacker.IstSchluessel(it);
				int behalten = Gebraucht(it, offen);
				if (schluessel && km != null)
				{
					// Keys never belong in the Quest Case, even if a
					// quest needs them. They don't stack - it is always about
					// the whole item. If the KM Case doesn't take it, a
					// needed key stays here, a surplus one goes home.
					if (await Verschieben(steuerung, it, 0, km))
					{
						b.InDenKmCase++;
						continue;
					}
				}
				if (behalten >= stueck)
				{
					b.Behalten++;
					continue;
				}
				int weg = stueck - behalten;
				if (await Verschieben(steuerung, it, (behalten > 0) ? weg : 0, inv.Stash))
				{
					b.InsVersteck++;
					if (behalten > 0)
					{
						b.Behalten++;
					}
				}
				else
				{
					b.KeinPlatz++;
				}
			}
			return b;
		}

		/// <summary>anzahl 0 = whole item, otherwise split off that many
		/// pieces. The game finds the slot and checks the grid filters (and
		/// Keymaster's limit for foreign keys) along the way.</summary>
		private static async Task<bool> Verschieben(InventoryController steuerung, Item was, int anzahl, CompoundItem ziel)
		{
			if (ziel?.Grids == null)
			{
				return false;
			}
			foreach (EFT.InventoryLogic.Grid raster in ziel.Grids)
			{
				if (raster == null || !raster.TryFindLocationForItem(was, out ItemAddress platz) || platz == null)
				{
					continue;
				}
				Diz.LanguageExtensions.OperationResult vorgang;
				if (anzahl > 0 && anzahl < Math.Max(1, was.StackObjectsCount))
				{
					vorgang = ItemManipulator.SplitExact(was, anzahl, platz, steuerung, steuerung, true);
				}
				else
				{
					vorgang = ItemManipulator.Move(was, platz, steuerung, true);
				}
				if (vorgang.Failed)
				{
					continue;
				}
				try
				{
					IResult r = await steuerung.TryRunNetworkTransaction(vorgang).AsManaged();
					if (r != null && r.Succeed)
					{
						return true;
					}
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up: " + Einpacker.Anzeigename(was) + " rejected - " + r?.Error);
				}
				catch (Exception ex)
				{
					MainPlugin.Log.LogWarning("[Aufgaben-Gepaeck] Clean-up: " + Einpacker.Anzeigename(was) + " - " + ex.Message);
				}
				return false;
			}
			return false;
		}
	}
}
