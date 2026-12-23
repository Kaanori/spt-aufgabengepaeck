using BepInEx.Unity.IL2CPP;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Versioning;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using EFT.UI.Matchmaker;
using HarmonyLib;
using Il2CppInterop.Runtime.Injection;
using SPTushonka.Reflection.Il2Cpp;
using SPTushonka.Reflection.Patching;
using System.Text.Json;
using UnityEngine;

[assembly: CompilationRelaxations(8)]
[assembly: RuntimeCompatibility(WrapNonExceptionThrows = true)]
[assembly: Debuggable(DebuggableAttribute.DebuggingModes.IgnoreSymbolStoreSequencePoints)]
[assembly: TargetFramework(".NETFramework,Version=v4.7.1", FrameworkDisplayName = ".NET Framework 4.7.1")]
[assembly: AssemblyCompany("AufgabenGepaeck")]
[assembly: AssemblyConfiguration("Release")]
[assembly: AssemblyDescription("Packs the quest items for the selected map before the raid")]
[assembly: AssemblyFileVersion("2.0.0.0")]
[assembly: AssemblyInformationalVersion("2.0.0")]
[assembly: AssemblyProduct("AufgabenGepaeck")]
[assembly: AssemblyTitle("Aufgaben-Gepaeck")]
[assembly: AssemblyVersion("2.0.0.0")]
namespace AufgabenGepaeck
{
	internal class Platzierung
	{
		public string Vorlage;

		public int Anzahl;
	}
	internal class Aufgabe
	{
		public string Id;

		public string Name;

		public string Karte;

		public readonly List<Platzierung> Platzierungen = new List<Platzierung>();
	}
	internal class Kartenangabe
	{
		public string Art;

		public readonly List<string> Karten = new List<string>();
	}
	/// <summary>A quest condition that requires items:
	/// <see cref="Anzahl"/> pieces of ONE of the <see cref="Ziele"/>
	/// (several templates are alternatives). Basis for tidying up
	/// the Quest Case after the raid.</summary>
	internal class Anforderung
	{
		public string BedingungId;

		public string Art;

		public readonly HashSet<string> Ziele = new HashSet<string>();

		public int Anzahl;

		public bool NurGefunden;
	}
	internal class Bedarf
	{
		public string Vorlage;

		public int Anzahl;

		// Extra piece for placing/leaving items (safety in case of a failed attempt).
		public int Reserve;

		public readonly List<string> Aufgaben = new List<string>();
	}
	// Resolves template IDs into readable item names. The source is the
	// server's language file - regardless of whether the item currently
	// exists as an object in the game. Exactly that was missing in the "fehlt:" messages.
	internal static class Gegenstandsnamen
	{
		private static Dictionary<string, string> _namen;

		public static int Anzahl => (_namen != null) ? _namen.Count : 0;

		public static string OrdnerSuchen(string spielordner)
		{
			// Since SPT 4.1 the server lives under SPT_Runtime/ - the same
			// move as for quests.json (DateiSuchen). Without this path
			// no language file was found, and the "fehlt:" messages
			// showed the bare template ID again.
			return new string[3]
			{
				Path.Combine(spielordner, "SPT_Runtime/SPT_Data/database/locales/global"),
				Path.Combine(spielordner, "SPT/SPT_Data/database/locales/global"),
				Path.Combine(spielordner, "SPT_Data/Server/database/locales/global")
			}.FirstOrDefault(Directory.Exists);
		}

		public static void Laden(string spielordner)
		{
			if (_namen != null)
			{
				return;
			}
			_namen = new Dictionary<string, string>();
			try
			{
				string ordner = OrdnerSuchen(spielordner);
				if (ordner == null)
				{
					return;
				}
				string datei = new string[2] { "ge.json", "en.json" }.Select((string n) => Path.Combine(ordner, n)).FirstOrDefault(File.Exists);
				if (datei == null)
				{
					return;
				}
				using JsonDocument dokument = JsonDocument.Parse(File.ReadAllText(datei), Json.Optionen);
				foreach (JsonProperty item in dokument.RootElement.EnumerateObject())
				{
					if (item.Name.EndsWith(" Name"))
					{
						string key = item.Name.Substring(0, item.Name.Length - 5);
						string text = Json.Text(item.Value);
						if (!string.IsNullOrEmpty(text))
						{
							_namen[key] = text;
						}
					}
				}
			}
			catch
			{
			}
		}

		public static string Name(string vorlage)
		{
			string value;
			if (_namen != null && !string.IsNullOrEmpty(vorlage) && _namen.TryGetValue(vorlage, out value))
			{
				return value;
			}
			return vorlage;
		}
	}

	/// <summary>Reading helpers that behave like the Newtonsoft casts of the 4.1 version.</summary>
	internal static class Json
	{
		public static readonly JsonDocumentOptions Optionen = new JsonDocumentOptions
		{
			CommentHandling = JsonCommentHandling.Skip,
			AllowTrailingCommas = true
		};

		/// <summary>Property of an object, or default (ValueKind Undefined).</summary>
		public static JsonElement Feld(JsonElement objekt, string name)
		{
			return (objekt.ValueKind == JsonValueKind.Object && objekt.TryGetProperty(name, out JsonElement e)) ? e : default;
		}

		public static string Text(JsonElement e)
		{
			switch (e.ValueKind)
			{
			case JsonValueKind.String: return e.GetString();
			case JsonValueKind.Number: return e.GetRawText();
			case JsonValueKind.True: return "True";
			case JsonValueKind.False: return "False";
			default: return null;
			}
		}

		public static int? Ganz(JsonElement e)
		{
			switch (e.ValueKind)
			{
			case JsonValueKind.Number: return Convert.ToInt32(e.GetDouble());
			case JsonValueKind.String: return Convert.ToInt32(e.GetString(), System.Globalization.CultureInfo.InvariantCulture);
			case JsonValueKind.True: return 1;
			case JsonValueKind.False: return 0;
			default: return null;
			}
		}

		public static bool Wahr(JsonElement e)
		{
			switch (e.ValueKind)
			{
			case JsonValueKind.True: return true;
			case JsonValueKind.String: return bool.TryParse(e.GetString(), out bool b) && b;
			case JsonValueKind.Number: return e.GetDouble() != 0.0;
			default: return false;
			}
		}
	}

	internal static class Aufgabendaten
	{
		private static readonly string[][] Kartenpaare = new string[2][]
		{
			new string[2] { "55f2d3fd4bdc2d5f408b4567", "59fc81d786f774390775787e" },
			new string[2] { "653e6760052c01c1c805532f", "65b8d6f5cdde2479cb2a3125" }
		};

		private static Dictionary<string, Aufgabe> _aufgaben;

		private static Dictionary<string, Kartenangabe> _kartenangaben;

		// For each quest, all conditions that require items (hand over,
		// leave, markers) - regardless of the map.
		private static Dictionary<string, List<Anforderung>> _anforderungen;

		public static bool Geladen => _aufgaben != null;

		public static string Meldung { get; private set; }

		public static string DateiSuchen(string spielordner, string wunschpfad)
		{
			if (!string.IsNullOrEmpty(wunschpfad))
			{
				if (!File.Exists(wunschpfad))
				{
					return null;
				}
				return wunschpfad;
			}
			// Order = age of the SPT folder layout, newest first.
			// Since SPT 4.1 the server lives under SPT_Runtime/ - the two
			// old paths lead nowhere there, and that is exactly why
			// packing failed from 4.1.6 on (warning "quest database
			// not found").
			return new string[3]
			{
				Path.Combine(spielordner, "SPT_Runtime/SPT_Data/database/templates/quests.json"),
				Path.Combine(spielordner, "SPT/SPT_Data/database/templates/quests.json"),
				Path.Combine(spielordner, "SPT_Data/Server/database/templates/quests.json")
			}.FirstOrDefault(File.Exists);
		}

		public static bool Laden(string spielordner, string wunschpfad)
		{
			if (_aufgaben != null)
			{
				return true;
			}
			string text = DateiSuchen(spielordner, wunschpfad);
			if (text == null)
			{
				Meldung = "The server's quest database was not found. Expected at <game folder>/SPT_Runtime/SPT_Data/database/templates/quests.json (older SPT versions: SPT/ or SPT_Data/Server/) - otherwise enter the path in the F12 menu.";
				return false;
			}
			Dictionary<string, Aufgabe> dictionary = new Dictionary<string, Aufgabe>();
			Dictionary<string, List<Anforderung>> anforderungen = new Dictionary<string, List<Anforderung>>();
			using JsonDocument dokument = JsonDocument.Parse(File.ReadAllText(text), Json.Optionen);
			foreach (JsonProperty item in dokument.RootElement.EnumerateObject())
			{
				JsonElement val = item.Value;
				if (val.ValueKind != JsonValueKind.Object)
				{
					continue;
				}
				// Since SPT 4.1, "conditions" is an object with the lists
				// AvailableForStart / AvailableForFinish / Fail - before, it
				// was the list itself. With the old "as JArray" this always
				// yielded null, and the mod had packed nothing since 4.1.6.
				JsonElement val2 = Json.Feld(val, "conditions");
				if (val2.ValueKind == JsonValueKind.Object)
				{
					val2 = Json.Feld(val2, "AvailableForFinish");
				}
				if (val2.ValueKind != JsonValueKind.Array)
				{
					continue;
				}
				Aufgabe aufgabe = null;
				foreach (JsonElement item2 in val2.EnumerateArray())
				{
					if (item2.ValueKind != JsonValueKind.Object)
					{
						continue;
					}
					string text2 = Json.Text(Json.Feld(item2, "conditionType"));
					AnforderungMerken(anforderungen, item.Name, text2, item2);
					if (text2 != "LeaveItemAtLocation" && text2 != "PlaceBeacon")
					{
						continue;
					}
					JsonElement val3 = Json.Feld(item2, "target");
					if (val3.ValueKind != JsonValueKind.Array)
					{
						continue;
					}
					int num = Json.Ganz(Json.Feld(item2, "value")).GetValueOrDefault(1);
					if (num < 1)
					{
						num = 1;
					}
					foreach (string item3 in val3.EnumerateArray().Select(Json.Text).Where((string t) => !string.IsNullOrEmpty(t)))
					{
						if (aufgabe == null)
						{
							aufgabe = new Aufgabe
							{
								Id = item.Name,
								Name = (Json.Text(Json.Feld(val, "QuestName")) ?? item.Name),
								Karte = (Json.Text(Json.Feld(val, "location")) ?? "any")
							};
						}
						aufgabe.Platzierungen.Add(new Platzierung
						{
							Vorlage = item3,
							Anzahl = num
						});
					}
				}
				if (aufgabe != null)
				{
					dictionary[aufgabe.Id] = aufgabe;
				}
			}
			_aufgaben = dictionary;
			_anforderungen = anforderungen;
			_kartenangaben = KartenangabenLaden(spielordner);
			Meldung = string.Format("{0} quests with bring-along items read{1}.", _aufgaben.Count, (_kartenangaben == null) ? " (without TaskListLocations - quests with map \"any\" stay imprecise)" : (", plus " + _kartenangaben.Count + " map entries from TaskListLocations"));
			return true;
		}

		private static void AnforderungMerken(Dictionary<string, List<Anforderung>> anforderungen, string aufgabeId, string art, JsonElement bedingung)
		{
			if (art != "HandoverItem" && art != "LeaveItemAtLocation" && art != "PlaceBeacon")
			{
				return;
			}
			JsonElement ziele = Json.Feld(bedingung, "target");
			if (ziele.ValueKind != JsonValueKind.Array)
			{
				return;
			}
			int anzahl = 1;
			try
			{
				anzahl = Json.Ganz(Json.Feld(bedingung, "value")).GetValueOrDefault(1);
			}
			catch
			{
			}
			Anforderung a = new Anforderung
			{
				BedingungId = Json.Text(Json.Feld(bedingung, "id")),
				Art = art,
				Anzahl = Math.Max(1, anzahl),
				NurGefunden = Json.Wahr(Json.Feld(bedingung, "onlyFoundInRaid"))
			};
			foreach (JsonElement z in ziele.EnumerateArray())
			{
				string t = Json.Text(z);
				if (!string.IsNullOrEmpty(t))
				{
					a.Ziele.Add(t);
				}
			}
			if (a.Ziele.Count == 0)
			{
				return;
			}
			if (!anforderungen.TryGetValue(aufgabeId, out List<Anforderung> liste))
			{
				liste = new List<Anforderung>();
				anforderungen[aufgabeId] = liste;
			}
			liste.Add(a);
		}

		/// <summary>All item conditions of the active quests, on
		/// every map. Completed conditions drop out; for partially
		/// handed-over ones only the remainder counts (profile counters).</summary>
		public static List<Anforderung> OffeneAnforderungen(EFT.Profile profil)
		{
			List<Anforderung> liste = new List<Anforderung>();
			if (_anforderungen == null || profil?.QuestsData == null)
			{
				return liste;
			}
			foreach (EFT.Quests.QuestStatusData q in profil.QuestsData)
			{
				if (q == null || (int)q.Status != 2 || string.IsNullOrEmpty(q.Id) || !_anforderungen.TryGetValue(q.Id, out List<Anforderung> bedingungen))
				{
					continue;
				}
				HashSet<string> erledigt = new HashSet<string>();
				if (q.CompletedConditions != null)
				{
					foreach (MongoID c in q.CompletedConditions)
					{
						erledigt.Add(c.ToString());
					}
				}
				foreach (Anforderung b in bedingungen)
				{
					if (!string.IsNullOrEmpty(b.BedingungId) && erledigt.Contains(b.BedingungId))
					{
						continue;
					}
					int rest = b.Anzahl;
					try
					{
						if (!string.IsNullOrEmpty(b.BedingungId) && profil.TaskConditionCounters != null
							&& profil.TaskConditionCounters.TryGetValue(new MongoID(b.BedingungId), out EFT.Quests.TaskConditionCounter zaehler) && zaehler != null)
						{
							rest -= zaehler.Value;
						}
					}
					catch
					{
					}
					if (rest <= 0)
					{
						continue;
					}
					Anforderung offen = new Anforderung
					{
						BedingungId = b.BedingungId,
						Art = b.Art,
						Anzahl = rest,
						NurGefunden = b.NurGefunden
					};
					offen.Ziele.UnionWith(b.Ziele);
					liste.Add(offen);
				}
			}
			return liste;
		}

		private static Dictionary<string, Kartenangabe> KartenangabenLaden(string spielordner)
		{
			string path = Path.Combine(spielordner, "BepInEx/plugins/TaskListLocations/quests.json");
			if (!File.Exists(path))
			{
				return null;
			}
			try
			{
				Dictionary<string, Kartenangabe> dictionary = new Dictionary<string, Kartenangabe>();
				using JsonDocument dokument = JsonDocument.Parse(File.ReadAllText(path), Json.Optionen);
				foreach (JsonProperty item in dokument.RootElement.EnumerateObject())
				{
					JsonElement val = item.Value;
					if (val.ValueKind != JsonValueKind.Object)
					{
						continue;
					}
					Kartenangabe kartenangabe = new Kartenangabe
					{
						Art = Json.Text(Json.Feld(val, "type"))
					};
					JsonElement val2 = Json.Feld(val, "locations");
					if (val2.ValueKind == JsonValueKind.Array)
					{
						kartenangabe.Karten.AddRange(val2.EnumerateArray().Select(Json.Text).Where((string k) => !string.IsNullOrEmpty(k)));
					}
					dictionary[item.Name] = kartenangabe;
				}
				return dictionary;
			}
			catch
			{
				return null;
			}
		}

		private static bool GleicheKarte(string a, string b)
		{
			if (string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b))
			{
				return false;
			}
			if (a.Equals(b, StringComparison.OrdinalIgnoreCase))
			{
				return true;
			}
			return Kartenpaare.Any((string[] paar) => paar.Any((string x) => x.Equals(a, StringComparison.OrdinalIgnoreCase)) && paar.Any((string x) => x.Equals(b, StringComparison.OrdinalIgnoreCase)));
		}

		private static double AnteilFuerKarte(Aufgabe aufgabe, string karte, bool ueberallMitnehmen)
		{
			if (string.IsNullOrEmpty(aufgabe.Karte) || !aufgabe.Karte.Equals("any", StringComparison.OrdinalIgnoreCase))
			{
				if (!GleicheKarte(aufgabe.Karte, karte))
				{
					return 0.0;
				}
				return 1.0;
			}
			Kartenangabe value = null;
			if (_kartenangaben != null)
			{
				_kartenangaben.TryGetValue(aufgabe.Id, out value);
			}
			if (value == null || value.Karten.Count == 0)
			{
				if (!ueberallMitnehmen)
				{
					return 0.0;
				}
				return 1.0;
			}
			switch (value.Art)
			{
			case "stash":
			case "find_in_raid":
				return 0.0;
			case "any_location":
				if (!ueberallMitnehmen)
				{
					return 0.0;
				}
				return 1.0;
			case "location_excluding":
				if (value.Karten.Any((string k) => GleicheKarte(k, karte)))
				{
					return 0.0;
				}
				if (!ueberallMitnehmen)
				{
					return 0.0;
				}
				return 1.0;
			case "many_location":
			{
				int num = value.Karten.Count((string k) => GleicheKarte(k, karte));
				if (num == 0)
				{
					return 0.0;
				}
				return (double)num / (double)value.Karten.Count;
			}
			default:
				if (!value.Karten.Any((string k) => GleicheKarte(k, karte)))
				{
					return 0.0;
				}
				return 1.0 / (double)value.Karten.Count;
			}
		}

		public static List<Bedarf> Berechnen(string karte, IEnumerable<string> laufendeAufgaben, bool ueberallMitnehmen, int deckel, int reserve = 0)
		{
			Dictionary<string, Bedarf> dictionary = new Dictionary<string, Bedarf>();
			if (_aufgaben == null || string.IsNullOrEmpty(karte))
			{
				return new List<Bedarf>();
			}
			foreach (string item in laufendeAufgaben)
			{
				if (!_aufgaben.TryGetValue(item, out var value))
				{
					continue;
				}
				double num = AnteilFuerKarte(value, karte, ueberallMitnehmen);
				if (num <= 0.0)
				{
					continue;
				}
				foreach (IGrouping<string, Platzierung> item2 in from p in value.Platzierungen
					group p by p.Vorlage)
				{
					int num2 = (int)Math.Ceiling((double)item2.Sum((Platzierung p) => p.Anzahl) * num);
					if (num2 >= 1)
					{
						if (deckel > 0)
						{
							num2 = Math.Min(num2, deckel);
						}
						if (!dictionary.TryGetValue(item2.Key, out var value2))
						{
							value2 = new Bedarf
							{
								Vorlage = item2.Key
							};
							dictionary[item2.Key] = value2;
						}
						value2.Anzahl += num2;
						if (!value2.Aufgaben.Contains(value.Name))
						{
							value2.Aufgaben.Add(value.Name);
						}
					}
				}
			}
			if (deckel > 0)
			{
				foreach (Bedarf value3 in dictionary.Values)
				{
					value3.Anzahl = Math.Min(value3.Anzahl, deckel);
				}
			}
			// Placements only contain PlaceBeacon/LeaveItemAtLocation, never HandoverItem.
			foreach (Bedarf value4 in dictionary.Values)
			{
				value4.Reserve = Math.Max(0, reserve);
			}
			return dictionary.Values.ToList();
		}
	}
	internal class Packbericht
	{
		public readonly List<string> Eingepackt = new List<string>();

		public readonly List<string> Fehlt = new List<string>();

		public readonly List<string> KeinPlatz = new List<string>();

		public bool NichtsZuTun
		{
			get
			{
				if (Eingepackt.Count == 0 && Fehlt.Count == 0)
				{
					return KeinPlatz.Count == 0;
				}
				return false;
			}
		}
	}
	internal static class Einpacker
	{
		public static InventoryController SteuererHolen()
		{
			ItemUiContext instance = ItemUiContext.Instance;
			if ((UnityEngine.Object)(object)instance == (UnityEngine.Object)null)
			{
				return null;
			}
			return instance._inventoryController;
		}

		public static string Anzeigename(Item gegenstand)
		{
			if (gegenstand == null)
			{
				return "?";
			}
			try
			{
				string text = gegenstand.LocalizedName();
				if (!string.IsNullOrEmpty(text))
				{
					return text;
				}
			}
			catch
			{
			}
			return gegenstand.StringTemplateId;
		}

		// Walks the item and everything inside it recursively. Deliberately via the
		// IItemContainer interface instead of the obfuscated class name -
		// that changes with every EFT update.
		internal static IEnumerable<Item> AlleGegenstaende(Item wurzel)
		{
			if (wurzel == null)
			{
				yield break;
			}
			yield return wurzel;
			CompoundItem halter = wurzel as CompoundItem;
			if (halter == null)
			{
				yield break;
			}
			foreach (EFT.InventoryLogic.IContainer behaelter in halter.Containers)
			{
				foreach (Item kind in behaelter.Items)
				{
					if (kind == null || kind == wurzel)
					{
						continue;
					}
					foreach (Item enkel in AlleGegenstaende(kind))
					{
						yield return enkel;
					}
				}
			}
		}

		private static int Bestand(Item wurzel, string vorlage)
		{
			return (from i in AlleGegenstaende(wurzel)
				where i.StringTemplateId == vorlage
				select i).Sum((Item i) => Math.Max(1, i.StackObjectsCount));
		}

		/// <summary>KM Case from Keymaster (LennoxP90). Its first grid only
		/// takes keys and keycards.</summary>
		internal const string KmCaseId = "6707ed1c4b4d4b6d00000001";

		internal static bool IstSchluessel(Item gegenstand)
		{
			try
			{
				return gegenstand != null && gegenstand.GetItemComponent<KeyComponent>() != null;
			}
			catch
			{
				return false;
			}
		}

		private static List<CompoundItem> Zielbehaelter(InventoryEquipment ausruestung, Item gegenstand)
		{
			//IL_0063: Unknown result type (might be due to invalid IL or missing references)
			//IL_0068: Unknown result type (might be due to invalid IL or missing references)
			//IL_006a: Unknown result type (might be due to invalid IL or missing references)
			List<EquipmentSlot> list = new List<EquipmentSlot>();
			bool tresor = MainPlugin.ZielSicherheitsbehaelter.Value;
			if (tresor && MainPlugin.ZielTresorZuerst.Value)
			{
				list.Add((EquipmentSlot)5);
			}
			if (MainPlugin.ZielRucksack.Value)
			{
				list.Add((EquipmentSlot)4);
			}
			if (MainPlugin.ZielWeste.Value)
			{
				list.Add((EquipmentSlot)6);
			}
			if (MainPlugin.ZielTaschen.Value)
			{
				list.Add((EquipmentSlot)8);
			}
			if (tresor && !MainPlugin.ZielTresorZuerst.Value)
			{
				list.Add((EquipmentSlot)5);
			}
			List<CompoundItem> list2 = new List<CompoundItem>();
			// Keys belong in the KM Case, never in the Quest Case.
			// Without a KM Case the old order applies - without the Quest Case.
			if (IstSchluessel(gegenstand))
			{
				CompoundItem km = ImSicherheitsbehaelterSuchen(ausruestung, KmCaseId);
				if (km != null)
				{
					list2.Add(km);
				}
			}
			// The Quest Case in the secure container takes priority over
			// everything else. Without the case everything stays as before.
			else if (MainPlugin.QuestCaseZuerst.Value)
			{
				CompoundItem koffer = QuestCaseSuchen(ausruestung);
				if (koffer != null)
				{
					list2.Add(koffer);
				}
			}
			foreach (EquipmentSlot item in list)
			{
				Slot slot = ausruestung.GetSlot(item);
				CompoundItem val = (slot != null) ? (slot.ContainedItem as CompoundItem) : null;
				if (val != null)
				{
					list2.Add(val);
				}
			}
			return list2;
		}

		// Looks for the Quest Case anywhere in the secure container (also
		// nested). Identified by the fixed template ID assigned by the
		// server part (AufgabenGepaeckServer.dll).
		internal static CompoundItem QuestCaseSuchen(InventoryEquipment ausruestung)
		{
			return ImSicherheitsbehaelterSuchen(ausruestung, QuestCaseFenster.KofferId);
		}

		internal static CompoundItem ImSicherheitsbehaelterSuchen(InventoryEquipment ausruestung, string vorlage)
		{
			Slot fach = ausruestung?.GetSlot(EquipmentSlot.SecuredContainer);
			CompoundItem tresor = fach?.ContainedItem as CompoundItem;
			if (tresor == null)
			{
				return null;
			}
			foreach (Item gegenstand in AlleGegenstaende(tresor))
			{
				if (gegenstand != tresor && gegenstand.StringTemplateId == vorlage && gegenstand is CompoundItem koffer)
				{
					return koffer;
				}
			}
			return null;
		}

		private static ItemAddress FreienPlatzSuchen(List<CompoundItem> ziele, Item gegenstand)
		{
			ItemAddress val = default(ItemAddress);
			foreach (CompoundItem item in ziele)
			{
				if (item.Grids == null)
				{
					continue;
				}
				EFT.InventoryLogic.Grid[] grids = item.Grids;
				for (int i = 0; i < grids.Length; i++)
				{
					if (grids[i].TryFindLocationForItem(gegenstand, out val) && val != null)
					{
						return val;
					}
				}
			}
			return null;
		}

		public static Packbericht Packen(InventoryController steuerung, List<Bedarf> bedarfsliste)
		{
			//IL_01de: Unknown result type (might be due to invalid IL or missing references)
			//IL_01e3: Unknown result type (might be due to invalid IL or missing references)
			//IL_01bd: Unknown result type (might be due to invalid IL or missing references)
			//IL_01c2: Unknown result type (might be due to invalid IL or missing references)
			//IL_01ee: Unknown result type (might be due to invalid IL or missing references)
			//IL_01cd: Unknown result type (might be due to invalid IL or missing references)
			Packbericht packbericht = new Packbericht();
			InventoryEquipment equipment = steuerung.Inventory.Equipment;
			EFT.InventoryLogic.Stash stash = steuerung.Inventory.Stash;
			if (equipment == null || stash == null)
			{
				return packbericht;
			}
			foreach (Bedarf bedarf in bedarfsliste.OrderByDescending((Bedarf b) => b.Anzahl))
			{
				int num = Bestand((Item)(object)equipment, bedarf.Vorlage);
				int basis = Math.Max(0, bedarf.Anzahl - num);
				int num2 = bedarf.Anzahl + bedarf.Reserve - num;
				if (num2 <= 0)
				{
					continue;
				}
				List<Item> list = (from i in AlleGegenstaende((Item)(object)stash)
					where i.StringTemplateId == bedarf.Vorlage
					orderby Math.Max(1, i.StackObjectsCount)
					select i).ToList();
				if (list.Count == 0)
				{
					if (basis > 0)
					{
						packbericht.Fehlt.Add(string.Format("{0}x {1} ({2})", basis, Aufgabenname(bedarf), string.Join(", ", bedarf.Aufgaben.ToArray())));
					}
					continue;
				}
				string arg = Anzeigename(list[0]);
				int num3 = 0;
				bool flag = false;
				foreach (Item item2 in list)
				{
					if (num2 <= 0)
					{
						break;
					}
					List<CompoundItem> list2 = Zielbehaelter(equipment, item2);
					if (list2.Count == 0)
					{
						flag = true;
						break;
					}
					ItemAddress val = FreienPlatzSuchen(list2, item2);
					if (val == null)
					{
						flag = true;
						break;
					}
					int num4 = Math.Max(1, item2.StackObjectsCount);
					int num5 = Math.Min(num2, num4);
					EFT.InventoryLogic.IOperationResult val2 = null;
					if (num5 < num4)
					{
						var val3 = EFT.InventoryLogic.ItemManipulator.SplitExact(item2, num5, val, (EFT.InventoryLogic.ItemController)(object)steuerung, (EFT.InventoryLogic.IDatabaseIdGenerator)(object)steuerung, true);
						if (val3.Succeeded)
						{
							val2 = (EFT.InventoryLogic.IOperationResult)(object)val3.Value;
						}
					}
					else
					{
						var val4 = EFT.InventoryLogic.ItemManipulator.Move(item2, val, (EFT.InventoryLogic.ItemController)(object)steuerung, true);
						if (val4.Succeeded)
						{
							val2 = (EFT.InventoryLogic.IOperationResult)(object)val4.Value;
						}
					}
					if (val2 == null)
					{
						flag = true;
						break;
					}
					if (!((EFT.InventoryLogic.ItemController)steuerung).CanExecute(val2))
					{
						flag = true;
						break;
					}
					((EFT.InventoryLogic.ItemController)steuerung).RunNetworkTransaction(val2, (Callback)null);
					num3 += num5;
					num2 -= num5;
				}
				if (num3 > 0)
				{
					int zusatz = Math.Max(0, num3 - basis);
					packbericht.Eingepackt.Add(zusatz > 0 ? $"{num3}x {arg} (+{zusatz} spare)" : $"{num3}x {arg}");
				}
				int basisRest = Math.Max(0, basis - num3);
				if (basisRest > 0)
				{
					string item = string.Format("{0}x {1} ({2})", basisRest, arg, string.Join(", ", bedarf.Aufgaben.ToArray()));
					if (flag)
					{
						packbericht.KeinPlatz.Add(item);
					}
					else
					{
						packbericht.Fehlt.Add(item);
					}
				}
			}
			return packbericht;
		}

		private static string Aufgabenname(Bedarf bedarf)
		{
			return Gegenstandsnamen.Name(bedarf.Vorlage);
		}
	}
	[BepInPlugin("com.kaan.aufgaben-gepaeck", "Aufgaben-Gepaeck", "2.0.0")]
	[BepInDependency("com.sptushonka.core")]
	// Soft: only so that StashManagementHelper is loaded BEFORE us and
	// QuestCaseSortieren finds its checks. Everything works without it.
	[BepInDependency(QuestCaseSortieren.HelferGuid, BepInDependency.DependencyFlags.SoftDependency)]
	public class MainPlugin : BasePlugin
	{
		internal static MainPlugin Selbst;

		internal static new ManualLogSource Log;

		internal static ConfigEntry<bool> Eingeschaltet;

		internal static ConfigEntry<bool> UeberallAufgaben;

		internal static ConfigEntry<int> HoechstzahlProGegenstand;

		internal static ConfigEntry<int> ReserveStuecke;

		internal static ConfigEntry<bool> ZielRucksack;

		internal static ConfigEntry<bool> ZielWeste;

		internal static ConfigEntry<bool> ZielTaschen;

		internal static ConfigEntry<bool> ZielSicherheitsbehaelter;

		internal static ConfigEntry<bool> ZielTresorZuerst;

		internal static ConfigEntry<bool> MeldungAnzeigen;

		internal static ConfigEntry<string> DatenbankPfad;

		internal static ConfigEntry<bool> QuestCaseZuerst;

		internal static ConfigEntry<bool> QuestCaseRollen;

		internal static ConfigEntry<int> QuestCaseZeilen;

		internal static ConfigEntry<int> QuestCaseRaste;

		internal static ConfigEntry<bool> QuestCaseWieLager;

		internal static ConfigEntry<bool> QuestCaseAufraeumen;

		public override void Load()
		{
			//IL_006a: Unknown result type (might be due to invalid IL or missing references)
			//IL_0074: Expected O, but got Unknown
			//IL_0191: Unknown result type (might be due to invalid IL or missing references)
			//IL_01a8: Unknown result type (might be due to invalid IL or missing references)
			//IL_01b5: Expected O, but got Unknown
			Selbst = this;
			Log = base.Log;
			Eingeschaltet = ((BasePlugin)this).Config.Bind<bool>("1. General", "Enabled", true, "Packs the quest items for the selected map when the raid starts.");
			UeberallAufgaben = ((BasePlugin)this).Config.Bind<bool>("1. General", "Include any-map quests", true, "Also pack items for quests that count on every map. Off if only map-specific quests should count.");
			HoechstzahlProGegenstand = ((BasePlugin)this).Config.Bind<int>("1. General", "Maximum per item", 10, new ConfigDescription("Safety net: never pack more than this many of one item. Matters mostly when TaskListLocations is missing - otherwise \"Is This a Reference\" would call for 24 WI-FI cameras. 0 turns the limit off.", (AcceptableValueBase)(object)new AcceptableValueRange<int>(0, 50), Array.Empty<object>()));
			ReserveStuecke = ((BasePlugin)this).Config.Bind<int>("1. General", "Spare items for place/leave objectives", 1, new ConfigDescription("Extra pieces per item type to take along for objectives where an item is placed or left in the raid (markers, beacons, packs), so one failed attempt does not cost the quest. Only taken if the stash has enough; never for hand-over items. Unused spares go back to the stash after the raid (Quest Case clean-up). 0 = off.", (AcceptableValueBase)(object)new AcceptableValueRange<int>(0, 3), Array.Empty<object>()));
			ZielRucksack = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Backpack", true, "Put into the backpack first.");
			ZielWeste = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Tactical rig", true, "Then into the rig.");
			ZielTaschen = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Pockets", true, "Then into the pockets.");
			ZielSicherheitsbehaelter = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Secure container", false, "Put into the secure container. Off, because its contents survive death - that removes all risk from bringing the items.");
			ZielTresorZuerst = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Secure container first", true, "If the secure container is allowed: fill it first instead of last. Otherwise quest items end up in the backpack as long as there is room.");
			MeldungAnzeigen = ((BasePlugin)this).Config.Bind<bool>("3. Display", "In-game message", true, "Briefly shows what was packed and what is missing after packing.");
			DatenbankPfad = ((BasePlugin)this).Config.Bind<string>("4. Advanced", "Path to quests.json", "", "Leave empty - the server's quest database is then found automatically. Only fill in if the SPT server is somewhere else.");
			QuestCaseZuerst = ((BasePlugin)this).Config.Bind<bool>("2. Destination", "Quest Case first", true, "If a Quest Case is in the secure container, it is filled before anything else - regardless of the 'Secure container' setting. Without the case nothing changes.");
			QuestCaseRollen = ((BasePlugin)this).Config.Bind<bool>("5. Quest Case", "Scrollable window", true, "The Quest Case window shows only a section and scrolls with the mouse wheel or the scroll bar. Off = the game's window at full height (then reaches past the screen). Applies the next time it is opened.");
			QuestCaseZeilen = ((BasePlugin)this).Config.Bind<int>("5. Quest Case", "Visible rows", 10, new ConfigDescription("How many rows the window shows at most. Also limited by the screen height.", (AcceptableValueBase)(object)new AcceptableValueRange<int>(3, 30), Array.Empty<object>()));
			QuestCaseRaste = ((BasePlugin)this).Config.Bind<int>("5. Quest Case", "Rows per wheel notch", 2, new ConfigDescription("How many rows the window scrolls per notch of the mouse wheel.", (AcceptableValueBase)(object)new AcceptableValueRange<int>(1, 10), Array.Empty<object>()));
			QuestCaseWieLager = ((BasePlugin)this).Config.Bind<bool>("5. Quest Case", "Sort like the stash", true, "The sort button arranges the Quest Case just like the stash (order, stacking, folding, rotating - the StashManagementHelper settings). Off = plain game sorting. Has no effect without StashManagementHelper.");
			QuestCaseAufraeumen = ((BasePlugin)this).Config.Bind<bool>("5. Quest Case", "Clean up after raid", true, "Back in the menu after a raid: anything in the Quest Case that no active quest needs goes to the stash. Keys go into the KM Case (Keymaster) if it has room, otherwise into the stash.");
			SettingsMigration.Run(Config, Log,
				("1. Allgemein", "Eingeschaltet", Eingeschaltet),
				("1. Allgemein", "Ueberall-Aufgaben mitnehmen", UeberallAufgaben),
				("1. Allgemein", "Hoechstzahl je Gegenstand", HoechstzahlProGegenstand),
				("1. Allgemein", "Spare items for place/leave objectives", ReserveStuecke),
				("2. Wohin", "Rucksack", ZielRucksack),
				("2. Wohin", "Taktische Weste", ZielWeste),
				("2. Wohin", "Taschen", ZielTaschen),
				("2. Wohin", "Sicherheitsbehaelter", ZielSicherheitsbehaelter),
				("2. Wohin", "Zuerst in den Sicherheitsbehaelter", ZielTresorZuerst),
				("3. Anzeige", "Meldung im Spiel", MeldungAnzeigen),
				("4. Fortgeschritten", "Pfad zur quests.json", DatenbankPfad),
				("2. Wohin", "Quest Case zuerst", QuestCaseZuerst),
				("5. Quest Case", "Fenster rollen", QuestCaseRollen),
				("5. Quest Case", "Sichtbare Zeilen", QuestCaseZeilen),
				("5. Quest Case", "Zeilen je Mausrad-Raste", QuestCaseRaste),
				("5. Quest Case", "Wie das Lager sortieren", QuestCaseWieLager),
				("5. Quest Case", "Nach dem Raid aufräumen", QuestCaseAufraeumen));
			// The window patch stands on its own: it should still work if
			// the raid screen changes some day.
			try
			{
				QuestCaseFenster.Anmelden();
			}
			catch (Exception ex)
			{
				Log.LogError((object)("[Aufgaben-Gepaeck] Quest Case window: could not hook in (" + ex.Message + ") - the window stays the game's normal window."));
			}
			try
			{
				QuestCaseSortieren.Anmelden();
			}
			catch (Exception ex)
			{
				Log.LogError((object)("[Aufgaben-Gepaeck] Quest Case sorting: could not hook in (" + ex.Message + ") - the Quest Case uses the game's sorting."));
			}
			try
			{
				Aufraeumer.Anmelden();
			}
			catch (Exception ex)
			{
				Log.LogError((object)("[Aufgaben-Gepaeck] Clean-up after raid: could not hook in (" + ex.Message + ")."));
			}
			MethodInfo methodInfo = AccessTools.Method(typeof(MatchMakerAcceptScreen), nameof(MatchMakerAcceptScreen.Show),
				new[] { typeof(EFT.IEftSession), typeof(RaidSettings), typeof(RaidSettings) });
			if (methodInfo == null)
			{
				Log.LogError((object)"[Aufgaben-Gepaeck] The raid screen has changed - MatchMakerAcceptScreen.Show(...) no longer exists. The mod does nothing.");
				return;
			}
			try
			{
				new RaidBildschirmPatch().Enable();
				Log.LogInfo((object)"[Aufgaben-Gepaeck] Active.");
			}
			catch (Exception ex)
			{
				Log.LogError((object)("[Aufgaben-Gepaeck] Could not hook in: " + ex.Message));
			}
		}

		private class RaidBildschirmPatch : ModulePatch
		{
			protected override MethodBase GetTargetMethod()
			{
				return AccessTools.Method(typeof(MatchMakerAcceptScreen), nameof(MatchMakerAcceptScreen.Show),
					new[] { typeof(EFT.IEftSession), typeof(RaidSettings), typeof(RaidSettings) });
			}

			[PatchPostfix]
			private static void Danach(EFT.IEftSession session, RaidSettings raidSettings, RaidSettings offlineRaidSettings)
			{
				NachRaidBildschirm(session, raidSettings, offlineRaidSettings);
			}
		}

		private static void NachRaidBildschirm(EFT.IEftSession session, RaidSettings raidSettings, RaidSettings offlineRaidSettings)
		{
			try
			{
				if (Eingeschaltet.Value)
				{
					Erledigen(session, raidSettings, offlineRaidSettings);
				}
			}
			catch (Exception ex)
			{
				Log.LogError((object)("[Aufgaben-Gepaeck] Error while packing: " + ex));
			}
		}

		private static void Erledigen(EFT.IEftSession session, RaidSettings raidSettings, RaidSettings offlineRaidSettings)
		{
			ManualLogSource logger = Log;
			string text = KarteBestimmen(raidSettings) ?? KarteBestimmen(offlineRaidSettings);
			if (string.IsNullOrEmpty(text))
			{
				logger.LogWarning((object)"[Aufgaben-Gepaeck] No map detected - nothing to do.");
				return;
			}
			Gegenstandsnamen.Laden(BepInEx.Paths.GameRootPath);
			if (!Aufgabendaten.Laden(BepInEx.Paths.GameRootPath, DatenbankPfad.Value))
			{
				logger.LogWarning((object)("[Aufgaben-Gepaeck] " + Aufgabendaten.Meldung));
				return;
			}
			logger.LogInfo((object)("[Aufgaben-Gepaeck] " + Aufgabendaten.Meldung));
			Profile val = ((session != null) ? ((EFT.IProfileSession)session).Profile : null);
			if (val == null || val.QuestsData == null)
			{
				logger.LogWarning((object)"[Aufgaben-Gepaeck] No profile with quests found.");
				return;
			}
			List<string> list = (from q in val.QuestsData.ToManagedList()
				where q != null && (int)q.Status == 2 && !string.IsNullOrEmpty(q.Id)
				select q.Id).ToList();
			List<Bedarf> list2 = Aufgabendaten.Berechnen(text, list, UeberallAufgaben.Value, HoechstzahlProGegenstand.Value, ReserveStuecke.Value);
			if (list2.Count == 0)
			{
				logger.LogInfo((object)$"[Aufgaben-Gepaeck] Map {text}: none of the {list.Count} active quests needs anything from home.");
				return;
			}
			InventoryController val2 = Einpacker.SteuererHolen();
			if (val2 == null)
			{
				logger.LogWarning((object)"[Aufgaben-Gepaeck] The inventory controller is not ready yet. Open the inventory once and press READY again.");
				return;
			}
			Packbericht packbericht = Einpacker.Packen(val2, list2);
			foreach (string item in packbericht.Eingepackt)
			{
				logger.LogInfo((object)("[Aufgaben-Gepaeck] packed: " + item));
			}
			foreach (string item2 in packbericht.Fehlt)
			{
				logger.LogInfo((object)("[Aufgaben-Gepaeck] missing in stash: " + item2));
			}
			foreach (string item3 in packbericht.KeinPlatz)
			{
				logger.LogInfo((object)("[Aufgaben-Gepaeck] no room: " + item3));
			}
			if (MeldungAnzeigen.Value)
			{
				MeldungZeigen(packbericht);
			}
		}

		private static void MeldungZeigen(Packbericht bericht)
		{
			if (!bericht.NichtsZuTun)
			{
				if (bericht.Eingepackt.Count > 0)
				{
					EFT.Communications.NotificationManager.DisplayMessageNotification("Aufgaben-Gepaeck: " + string.Join(", ", bericht.Eingepackt.ToArray()), (ENotificationDurationType)1, (ENotificationIconType)5, (Color?)null);
				}
				List<string> list = new List<string>();
				list.AddRange(bericht.Fehlt.Select((string z) => "missing: " + z));
				list.AddRange(bericht.KeinPlatz.Select((string z) => "no room: " + z));
				if (list.Count > 0)
				{
					EFT.Communications.NotificationManager.DisplayWarningNotification("Aufgaben-Gepaeck - " + string.Join(" | ", list.ToArray()), (ENotificationDurationType)1);
				}
			}
		}

		private static string KarteBestimmen(RaidSettings einstellungen)
		{
			if (einstellungen == null)
			{
				return null;
			}
			var selectedLocation = einstellungen.SelectedLocation;
			if (selectedLocation == null)
			{
				return null;
			}
			if (!string.IsNullOrEmpty(selectedLocation._Id))
			{
				return selectedLocation._Id;
			}
			return null;
		}
	}
}
