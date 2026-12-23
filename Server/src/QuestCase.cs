// ---------------------------------------------------------------
//  Quest Case - server part of Aufgaben-Gepaeck
//
//  A new container: 2x2 in size, fits into every
//  secure container and has one grid inside of (by default)
//  10 x 30 = 300 cells. The Aufgaben-Gepaeck plugin packs the
//  quest items in here first, and the window in
//  game scrolls, because 30 rows don't fit on the screen.
//
//  The idea (case in the secure container, scrollable window)
//  comes from Keymaster by LennoxP90 (MIT) - the code here is
//  written independently.
//
//  How it works:
//  1. At startup the ammunition case (2x2, own model) is
//     cloned. The grid is replaced: takes everything EXCEPT things
//     that have grids themselves (backpacks, vests, cases,
//     secure containers ...) - no containers inside the container.
//  2. The new ID is entered into the filters of ALL
//     secure containers - at startup and once more
//     on the first client request, so that containers from other
//     mods (and filters that SVM & co. rewrite later) are
//     covered too.
//  3. Therapist sells it (level/price in questcase.json).
//
//  The database in the game folder stays untouched - everything
//  happens at runtime in memory.
// ---------------------------------------------------------------
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Http;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common.Tables;
using SPTarkov.Server.Core.Models.Spt.Mod;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Servers.Http;
using SPTarkov.Server.Core.Services.Modding.Custom;
using SPTarkov.Common.Models.Logging;

using Pfad = System.IO.Path;

namespace AufgabenGepaeckServer;

public record ModMetadata : IModMetadata
{
    public string ModGuid { get; init; } = "com.kaan.aufgaben-gepaeck.server";
    public string Name { get; init; } = "Aufgaben-Gepaeck (Quest Case)";
    public string Author { get; init; } = "Kaan";
    public List<string>? Contributors { get; init; } = new();
    public SemanticVersioning.Version Version { get; init; } = new(2, 0, 0);
    public SemanticVersioning.Range SptVersion { get; init; } = new("~5.0.0");
    public bool HasPrepatcher { get; init; } = false;
    public List<string>? Incompatibilities { get; init; } = new();
    public Dictionary<string, SemanticVersioning.Range>? ModDependencies { get; init; } = new();
    public string? Url { get; init; } = "";
    public string License { get; init; } = "MIT";
}

/// <summary>Settings from questcase.json next to the DLL.</summary>
public sealed class Einstellungen
{
    public int Breite { get; set; } = 10;
    public int Hoehe { get; set; } = 30;
    public string Haendler { get; set; } = Koffer.Therapeutin;
    public int Stufe { get; set; } = 1;
    public double Preis { get; set; } = 50000;
    public bool BeimHaendler { get; set; } = true;
}

public static class Koffer
{
    // Fixed IDs - must NEVER change, otherwise bought cases
    // (including contents) disappear from the profile. The client
    // (AufgabenGepaeck.dll) knows the same ID.
    public const string KofferId = "61afb620726b3782be0c8801";
    public const string AngebotId = "61afb620726b3782be0c8802";
    public const string FachId = "61afb620726b3782be0c8803";

    // Donor: ammunition case - 2x2 out of the box, own 3D model.
    public const string Spender = "5aafbde786f774389d0cbc0f";

    public const string Therapeutin = "54cb57776803fa99248b456e";
    public const string Rubel = "5449016a4bdc2d6f028b456f";
    public const string HandbuchBehaelter = "5b5f6fa186f77409407a7eb7";
    public const string FachVorlage = "55d329c24bdc2d892f8b4567";

    // Template classes (parent nodes)
    public const string Wurzel = "54009119af1c881c07000029";          // Item
    public const string Sicherheitsbehaelter = "5448bf274bdc2dfc2f8b456a"; // MobContainer
    public const string EinfacherBehaelter = "5795f317245977243854e041";   // SimpleContainer (cases, pouches)

    /// <summary>Classes whose members have grids. They are listed as a
    /// whole class in the exclusion filter - so the exclusion also
    /// applies to containers a mod only creates after us.</summary>
    public static readonly string[] BehaelterKlassen =
    {
        "5448e53e4bdc2d60728b4567", // Backpack
        "5448e5284bdc2dcb718b4567", // Vest (including plate carriers with pouches)
        EinfacherBehaelter,         // SimpleContainer - also the Quest Case itself
        Sicherheitsbehaelter,       // MobContainer
        "5671435f4bdc2d96058b4569", // LockableContainer
        "566abbb64bdc2d144c8b457d", // Stash
        "557596e64bdc2dc2118b4571", // Pockets
        "566965d44bdc2d814c8b4571", // LootContainer
        "62f109593b54472778797866", // RandomLootContainer
        "63da6da4784a55176c018dba", // HideoutAreaContainer
        "567583764bdc2d98058b456e", // StationaryContainer
    };

    private static readonly JsonSerializerOptions Leseweise = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    public static Einstellungen EinstellungenLesen(out string quelle)
    {
        var pfad = Pfad.Combine(
            Pfad.GetDirectoryName(Assembly.GetExecutingAssembly().Location) ?? ".",
            "questcase.json");
        Einstellungen cfg;
        if (!File.Exists(pfad))
        {
            quelle = "defaults (no questcase.json)";
            cfg = new Einstellungen();
        }
        else
        {
            try
            {
                quelle = "questcase.json";
                cfg = JsonSerializer.Deserialize<Einstellungen>(File.ReadAllText(pfad), Leseweise)
                      ?? new Einstellungen();
            }
            catch (Exception ex)
            {
                quelle = "questcase.json unreadable (" + ex.Message + ") - defaults";
                cfg = new Einstellungen();
            }
        }
        // Catch nonsensical values instead of building a broken case.
        cfg.Breite = Math.Clamp(cfg.Breite, 1, 20);
        cfg.Hoehe = Math.Clamp(cfg.Hoehe, 1, 100);
        cfg.Stufe = Math.Clamp(cfg.Stufe, 1, 4);
        if (cfg.Preis < 1) cfg.Preis = 1;
        return cfg;
    }

    /// <summary>All classes above a template, the template itself first.</summary>
    public static List<MongoId> Kette(TemplateTable vorlagen, MongoId id)
    {
        var kette = new List<MongoId>();
        var aktuell = id;
        // Protection against broken mod templates that point to themselves
        for (int i = 0; i < 32 && vorlagen.Items.TryGetValue(aktuell, out var v); i++)
        {
            kette.Add(aktuell);
            if (v.Parent == aktuell) break;
            aktuell = v.Parent;
        }
        return kette;
    }

    public static bool IstSicherheitsbehaelter(TemplateTable vorlagen, MongoId id)
    {
        var sb = new MongoId(Sicherheitsbehaelter);
        var kette = Kette(vorlagen, id);
        // The class itself is not a container, only its members
        return kette.Count > 1 && kette.Skip(1).Contains(sb);
    }

    /// <summary>Enters the case into the grid filters of all
    /// secure containers. Returns how many filters were newly
    /// added, and collects containers where an exclusion blocks the
    /// whole case class (we deliberately don't resolve that).</summary>
    public static (int neu, List<string> gesperrt) InSicherheitsbehaelterEintragen(TemplateTable vorlagen)
    {
        var koffer = new MongoId(KofferId);
        var kette = Kette(vorlagen, koffer);
        var gesperrt = new List<string>();
        int neu = 0;

        foreach (var (id, vorlage) in vorlagen.Items)
        {
            if (vorlage.Properties?.Grids is null || !IstSicherheitsbehaelter(vorlagen, id))
                continue;

            foreach (var fach in vorlage.Properties.Grids)
            {
                if (fach.Properties?.Filters is null) continue;
                foreach (var filter in fach.Properties.Filters)
                {
                    // Remove our own ID from an exclusion (only exactly
                    // this one - releasing a whole class would also let
                    // foreign cases through).
                    if (filter.ExcludedFilter is not null && filter.ExcludedFilter.Remove(koffer))
                        neu++;
                    if (filter.ExcludedFilter is not null && kette.Skip(1).Any(filter.ExcludedFilter.Contains))
                        gesperrt.Add($"{vorlage.Name} ({id})");

                    // Empty filter = no restriction, nothing to do.
                    if (filter.Filter is null || filter.Filter.Count == 0) continue;
                    // Already allowed (directly or through a class, e.g. "Item")?
                    if (kette.Any(filter.Filter.Contains)) continue;
                    if (filter.Filter.Add(koffer)) neu++;
                }
            }
        }
        return (neu, gesperrt);
    }

    /// <summary>Keeps the case's exclusion filter up to date: every
    /// template with its own grids that isn't already excluded
    /// through its class is added individually (mod containers with
    /// an unusual class).</summary>
    public static int AusschlussNachziehen(TemplateTable vorlagen)
    {
        if (!vorlagen.Items.TryGetValue(new MongoId(KofferId), out var koffer))
            return 0;
        var ausschluss = koffer.Properties?.Grids?.FirstOrDefault()?.Properties?.Filters?
            .FirstOrDefault()?.ExcludedFilter;
        if (ausschluss is null) return 0;

        var klassen = BehaelterKlassen.Select(k => new MongoId(k)).ToHashSet();
        int neu = 0;
        foreach (var (id, vorlage) in vorlagen.Items)
        {
            if (vorlage.Properties?.Grids is null || !vorlage.Properties.Grids.Any()) continue;
            if (Kette(vorlagen, id).Any(klassen.Contains)) continue;
            if (ausschluss.Add(id)) neu++;
        }
        return neu;
    }

    public static Grid FachBauen(int breite, int hoehe) => new Grid
    {
        Name = "main",
        Id = FachId,
        Parent = KofferId,
        Prototype = FachVorlage,
        Properties = new GridProperties
        {
            CellsH = breite,
            CellsV = hoehe,
            MinCount = 0,
            MaxCount = 0,
            MaxWeight = 0,
            IsSortingTable = false,
            Filters = new List<GridFilter>
            {
                new GridFilter
                {
                    // Everything allowed ...
                    Filter = new HashSet<MongoId> { new(Wurzel) },
                    // ... except things with their own grids
                    ExcludedFilter = BehaelterKlassen.Select(k => new MongoId(k)).ToHashSet()
                }
            }
        }
    };
}

/// <summary>At server start: create the case, trader offer, filters.
/// Runs before trader registration and long before the profiles
/// are loaded (after that CustomItemService takes no new templates).</summary>
[Injectable(TypePriority = OnLoadOrder.GameCallbacks + 1)]
public class BeimStart(
    ISptLogger<BeimStart> logger,
    TemplateTable vorlagen,
    TradersTable haendler,
    CustomItemService itemDienst) : IOnLoad
{
    public Task OnLoadAsync(CancellationToken abbruch)
    {
        try
        {
            var cfg = Koffer.EinstellungenLesen(out var quelle);

            const string name = "Quest Case";
            const string kurz = "Quest";
            var ergebnis = itemDienst.CreateItemFromClone(new NewItemFromCloneDetails
            {
                ItemTplToClone = new MongoId(Koffer.Spender),
                ParentId = new MongoId(Koffer.EinfacherBehaelter),
                NewId = new MongoId(Koffer.KofferId),
                NewItemName = "item_container_questcase",
                OverrideProperties = new TemplateItemProperties
                {
                    Name = name,
                    ShortName = kurz,
                    Description = "questcase",
                    Width = 2,
                    Height = 2,
                    Weight = 0.5,
                    BackgroundColor = "green",
                    CanSellOnRagfair = false,
                    CanRequireOnRagfair = false,
                    ExaminedByDefault = true,
                    Grids = new List<Grid> { Koffer.FachBauen(cfg.Breite, cfg.Hoehe) }
                },
                AddToHandbook = true,
                HandbookParentId = Koffer.HandbuchBehaelter,
                HandbookPriceRoubles = cfg.Preis,
                // false = not in the flea market price list, but on the
                // global loot blacklist: the case doesn't show up as loot
                // or on bots, only at the trader.
                AddToFleaPriceDb = false,
                AddToWeaponShelf = false,
                Locales = new Dictionary<string, LocaleDetails>
                {
                    // "en" first: languages without their own entry get the first one.
                    ["en"] = new LocaleDetails
                    {
                        Name = name,
                        ShortName = kurz,
                        Description = "A compact organiser that fits into any secure container. "
                                      + $"Inside: {cfg.Breite} x {cfg.Hoehe} cells for everything "
                                      + "you have to bring into a raid - but no other containers. "
                                      + "Aufgaben-Gepaeck packs your quest items here first."
                    },
                    ["ge"] = new LocaleDetails
                    {
                        Name = "Aufgaben-Koffer",
                        ShortName = kurz,
                        Description = "Ein kompakter Organizer, der in jeden Sicherheitsbehälter passt. "
                                      + $"Innen {cfg.Breite} x {cfg.Hoehe} Felder für alles, was in den "
                                      + "Einsatz mitmuss - aber keine weiteren Behälter. "
                                      + "Das Aufgaben-Gepäck packt Aufgaben-Gegenstände zuerst hier hinein."
                    }
                }
            }, Assembly.GetExecutingAssembly());

            if (!ergebnis.Success)
            {
                logger.Error("[Quest Case] Not created: "
                             + string.Join("; ", ergebnis.Errors ?? new List<string>()));
                return Task.CompletedTask;
            }

            var angebot = cfg.BeimHaendler ? Anbieten(cfg) : "no trader";
            var einzeln = Koffer.AusschlussNachziehen(vorlagen);
            var (neu, gesperrt) = Koffer.InSicherheitsbehaelterEintragen(vorlagen);

            logger.Success($"[Quest Case] Created ({Koffer.KofferId}), grid {cfg.Breite}x{cfg.Hoehe}. "
                           + $"Added to {neu} secure container filters, "
                           + $"{einzeln} individual containers excluded. Offer: {angebot}. Source: {quelle}");
            if (gesperrt.Count > 0)
                logger.Warning("[Quest Case] These secure containers block all cases by exclusion "
                               + "and therefore do not accept it: " + string.Join(", ", gesperrt.Distinct()));
        }
        catch (Exception ex)
        {
            logger.Error("[Quest Case] " + ex);
        }

        return Task.CompletedTask;
    }

    private string Anbieten(Einstellungen cfg)
    {
        var trader = haendler.GetTrader(new MongoId(cfg.Haendler));
        if (trader?.Assort is null)
            return $"Trader {cfg.Haendler} not found";

        var angebotId = new MongoId(Koffer.AngebotId);
        trader.Assort.Items.Add(new Item
        {
            Id = angebotId,
            Template = new MongoId(Koffer.KofferId),
            ParentId = "hideout",
            SlotId = "hideout",
            Upd = new Upd { UnlimitedCount = true, StackObjectsCount = 9999999 }
        });
        trader.Assort.BarterScheme[angebotId] = new List<List<BarterScheme>>
        {
            new() { new BarterScheme { Template = new MongoId(Koffer.Rubel), Count = cfg.Preis } }
        };
        trader.Assort.LoyalLevelItems[angebotId] = cfg.Stufe;

        return $"{trader.Base?.Nickname ?? cfg.Haendler} level {cfg.Stufe}, {cfg.Preis:N0} roubles";
    }
}

/// <summary>Once on the first client request: catch up on secure
/// containers and containers that other mods only added or
/// rewrote after us. Never answers a request itself.</summary>
[Injectable(InjectionType.Singleton)]
public class Nachziehen(
    ISptLogger<Nachziehen> logger,
    TemplateTable vorlagen) : IHttpListener
{
    private int _erledigt;

    public bool CanHandle(HttpContext context)
    {
        if (Interlocked.Exchange(ref _erledigt, 1) == 0)
        {
            try
            {
                if (vorlagen.Items.ContainsKey(new MongoId(Koffer.KofferId)))
                {
                    var einzeln = Koffer.AusschlussNachziehen(vorlagen);
                    var (neu, gesperrt) = Koffer.InSicherheitsbehaelterEintragen(vorlagen);
                    if (neu + einzeln > 0)
                        logger.Success($"[Quest Case] Caught up: {neu} more secure container filters, "
                                       + $"{einzeln} more containers excluded (mods loaded later).");
                    if (gesperrt.Count > 0)
                        logger.Warning("[Quest Case] Block all cases by exclusion: "
                                       + string.Join(", ", gesperrt.Distinct()));
                }
            }
            catch (Exception ex)
            {
                logger.Error("[Quest Case] Catch-up failed: " + ex.Message);
            }
        }

        return false;   // always: this mod answers no requests
    }

    public Task HandleAsync(MongoId sessionId, HttpContext context,
                            CancellationToken abbruch = default)
        => Task.CompletedTask;
}
