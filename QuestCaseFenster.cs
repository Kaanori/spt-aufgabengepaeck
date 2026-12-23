// ---------------------------------------------------------------
//  Quest Case - scrollable window
//
//  The Quest Case has one 10 x 30 grid (server part).
//  The game builds a container window at full grid height:
//  30 rows of 63 px = 1890 px, which fits on no screen.
//
//  Solution: the game's REAL grid stays as it is - with
//  all Tetris slots, drag & drop, highlights and the
//  sort button. It is only hung into a frame that merely
//  shows a section (RectMask2D) and moves the content when
//  scrolling. EFT scrolls the stash the same way: its grid also
//  sits shifted behind a mask, and GridView computes the
//  drop position via InverseTransformPoint - so shifting the
//  parent does not disturb it.
//
//  Controls: mouse wheel (whole rows), scrollbar on the right, and while
//  dragging an item the window scrolls by itself when you
//  move to the top or bottom edge.
//
//  Idea (case with a scrollable window) from Keymaster by LennoxP90
//  (MIT). Keymaster replaces the grid with its own rows, which only
//  works for 1x1 keys - here the game's grid is kept.
//
//  Safety net: if anything goes wrong while hooking it in, everything is
//  reverted and the normal game window stays. It can be turned off
//  completely in the F12 menu ("5. Quest Case" -> "Fenster rollen").
// ---------------------------------------------------------------
using System;
using System.Reflection;
using EFT.InventoryLogic;
using EFT.Settings.Game;
using EFT.UI;
using EFT.UI.DragAndDrop;
using HarmonyLib;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.Injection;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using SPTushonka.Reflection.Patching;
using Grid = EFT.InventoryLogic.Grid;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace AufgabenGepaeck
{
	internal static class QuestCaseFenster
	{
		// Must match the ID in the server part (Server/src/QuestCase.cs).
		internal const string KofferId = "61afb620726b3782be0c8801";

		public static void Anmelden()
		{
			MethodInfo ziel = AccessTools.Method(typeof(GridWindow), "Show", new Type[5]
			{
				typeof(CompoundItem),
				typeof(ItemContext),
				typeof(ItemController),
				typeof(ItemUiContext),
				typeof(GameSettingsGroup.EPriorityWindowMode)
			});
			if (ziel == null)
			{
				throw new MissingMethodException("GridWindow.Show(CompoundItem, ItemContext, ItemController, ItemUiContext, EPriorityWindowMode) no longer exists");
			}
			// Unity calls OnScroll only if the IL2CPP class has the interface; SPT's
			// injector takes it from the C# declaration. Registering here, before the
			// patch is on, makes a failure leave the normal game window in place.
			if (!ClassInjector.IsTypeRegisteredInIl2Cpp<QuestCaseRollbereich>())
			{
				ClassInjector.RegisterTypeInIl2Cpp<QuestCaseRollbereich>();
			}
			new FensterPatch().Enable();
			MainPlugin.Log.LogInfo("[Aufgaben-Gepaeck] Quest Case window ready.");
		}

		private class FensterPatch : ModulePatch
		{
			protected override MethodBase GetTargetMethod()
			{
				return AccessTools.Method(typeof(GridWindow), nameof(GridWindow.Show), new[]
				{
					typeof(CompoundItem), typeof(ItemContext), typeof(ItemController),
					typeof(ItemUiContext), typeof(GameSettingsGroup.EPriorityWindowMode)
				});
			}

			[PatchPostfix]
			private static void Danach(GridWindow __instance, CompoundItem compoundItem)
			{
				NachFensterAuf(__instance, compoundItem);
			}
		}

		private static void NachFensterAuf(GridWindow __instance, CompoundItem compoundItem)
		{
			try
			{
				if (!MainPlugin.QuestCaseRollen.Value || compoundItem == null || compoundItem.StringTemplateId != KofferId)
				{
					return;
				}
				ContainedGridsView raster = __instance._containedGrids;
				if (raster == null)
				{
					return;
				}
				QuestCaseRollbereich.Einhaengen(raster, compoundItem);
			}
			catch (Exception ex)
			{
				MainPlugin.Log.LogError("[Aufgaben-Gepaeck] Quest Case window: " + ex.Message + " - normal window stays.");
			}
		}
	}

	/// <summary>
	/// Frame around the game's grid: shows a section and shifts
	/// the grid inside it. Sits where the grid used to sit in the
	/// window; the grid itself hangs below it.
	/// </summary>
	internal sealed class QuestCaseRollbereich : MonoBehaviour, IScrollHandler, IEventSystemHandler
	{
		public QuestCaseRollbereich(IntPtr pointer) : base(pointer) { }

		private const float Zelle = 63f;

		private const float BalkenBreite = 10f;

		private const float BalkenAbstand = 2f;

		// Space left above the grid for the window's header and border
		private const float FensterRand = 160f;

		// While dragging: this close to the edge (px) the window starts to scroll ...
		private const float KantenBand = 40f;

		// ... namely one row per this many seconds.
		private const float KantenTakt = 0.15f;

		private RectTransform _rahmen;

		private RectTransform _inhalt;

		private ContainedGridsView _raster;

		private CompoundItem _koffer;

		private LayoutElement _layout;

		private bool _inhaltHatFitter;

		private Canvas _leinwand;

		private Scrollbar _balken;

		private RectTransform _balkenRt;

		private bool _balkenWirdGesetzt;

		private float _oben;

		private float _inhaltB;

		private float _inhaltH;

		private float _sichtH;

		private float _naechsteKante;

		private Vector2 _zuletztGesetzt = new Vector2(-1f, -1f);

		// Il2Cpp array: GetWorldCorners would only fill a copy of a managed Vector3[].
		private readonly Il2CppStructArray<Vector3> _ecken = new Il2CppStructArray<Vector3>(4);

		public static void Einhaengen(ContainedGridsView raster, CompoundItem koffer)
		{
			RectTransform inhalt = raster.transform as RectTransform;
			Transform platz = (inhalt != null) ? inhalt.parent : null;
			if (inhalt == null || platz == null)
			{
				return;
			}
			if (platz.GetComponent<QuestCaseRollbereich>() != null)
			{
				return; // already hooked in
			}

			// Remember the grid's placement - for the frame and for reverting
			int stelle = inhalt.GetSiblingIndex();
			Vector2 ankerMin = inhalt.anchorMin;
			Vector2 ankerMax = inhalt.anchorMax;
			Vector2 drehpunkt = inhalt.pivot;
			Vector2 lage = inhalt.anchoredPosition;
			Vector2 groesse = inhalt.sizeDelta;

			GameObject neu = new GameObject("QuestCaseRollbereich", Il2CppType.Of<RectTransform>());
			try
			{
				RectTransform rahmen = (RectTransform)neu.transform;
				rahmen.SetParent(platz, false);
				rahmen.SetSiblingIndex(stelle);
				rahmen.anchorMin = ankerMin;
				rahmen.anchorMax = ankerMax;
				rahmen.pivot = drehpunkt;
				rahmen.anchoredPosition = lage;
				rahmen.localScale = Vector3.one;
				// Mask: shows only the section and keeps clicks outside it
				// from reaching the grid at all.
				neu.AddComponent<RectMask2D>();
				LayoutElement layout = neu.AddComponent<LayoutElement>();

				inhalt.SetParent(rahmen, false);
				inhalt.anchorMin = new Vector2(0f, 1f);
				inhalt.anchorMax = new Vector2(0f, 1f);
				inhalt.pivot = new Vector2(0f, 1f);
				inhalt.anchoredPosition = Vector2.zero;

				QuestCaseRollbereich bereich = neu.AddComponent<QuestCaseRollbereich>();
				bereich.Starten(rahmen, inhalt, raster, koffer, layout);
			}
			catch
			{
				// Revert: put the grid back in its old place
				if (inhalt != null && inhalt.parent != platz)
				{
					inhalt.SetParent(platz, false);
					inhalt.SetSiblingIndex(stelle);
					inhalt.anchorMin = ankerMin;
					inhalt.anchorMax = ankerMax;
					inhalt.pivot = drehpunkt;
					inhalt.anchoredPosition = lage;
					inhalt.sizeDelta = groesse;
				}
				UnityEngine.Object.Destroy(neu);
				throw;
			}
		}

		private void Starten(RectTransform rahmen, RectTransform inhalt, ContainedGridsView raster, CompoundItem koffer, LayoutElement layout)
		{
			_rahmen = rahmen;
			_inhalt = inhalt;
			_raster = raster;
			_koffer = koffer;
			_layout = layout;
			_layout.flexibleWidth = 0f;
			_layout.flexibleHeight = 0f;
			// If the grid brings its own sizing rule, we let
			// it determine its size itself and only read it off.
			_inhaltHatFitter = inhalt.GetComponent<ContentSizeFitter>() != null;
			Canvas c = GetComponentInParent<Canvas>();
			_leinwand = (c != null) ? c.rootCanvas : null;
			_balken = BalkenBauen();
			Messen();
			Anwenden();
		}

		private void LateUpdate()
		{
			if (_inhalt == null)
			{
				// Window is being torn down
				UnityEngine.Object.Destroy(base.gameObject);
				return;
			}
			Messen();
			KanteBeimZiehen();
			Anwenden();
		}

		/// <summary>How big is the grid really? Three sources, the
		/// largest wins: the game's layout, the actual position
		/// of the grid views and the case's own grid size
		/// (which is already correct before the layout has been computed).</summary>
		private void Messen()
		{
			float b = LayoutUtility.GetPreferredWidth(_inhalt);
			float h = LayoutUtility.GetPreferredHeight(_inhalt);
			if (_inhaltHatFitter)
			{
				b = Mathf.Max(b, _inhalt.rect.width);
				h = Mathf.Max(h, _inhalt.rect.height);
			}
			GridView[] ansichten = _raster.GridViews;
			if (ansichten != null)
			{
				foreach (GridView ansicht in ansichten)
				{
					if (ansicht == null || !ansicht.gameObject.activeSelf)
					{
						continue;
					}
					((RectTransform)ansicht.transform).GetWorldCorners(_ecken);
					for (int i = 0; i < 4; i++)
					{
						// Origin of the content = top left corner (pivot 0/1)
						Vector3 p = _inhalt.InverseTransformPoint(_ecken[i]);
						b = Mathf.Max(b, p.x);
						h = Mathf.Max(h, 0f - p.y);
					}
				}
			}
			Grid[] faecher = _koffer.Grids;
			if (faecher != null && faecher.Length == 1 && faecher[0] != null)
			{
				b = Mathf.Max(b, faecher[0].GridWidth * Zelle);
				h = Mathf.Max(h, faecher[0].GridHeight * Zelle);
			}
			_inhaltB = Mathf.Max(b, Zelle);
			_inhaltH = Mathf.Max(h, Zelle);
		}

		private float HoechsteSichtHoehe()
		{
			float max = MainPlugin.QuestCaseZeilen.Value * Zelle;
			if (_leinwand != null)
			{
				// Screen height in the frame's units
				RectTransform l = (RectTransform)_leinwand.transform;
				float massstab = (_rahmen.lossyScale.y > 0.0001f) ? (l.lossyScale.y / _rahmen.lossyScale.y) : 1f;
				float bildschirm = l.rect.height * massstab;
				if (bildschirm > 0f)
				{
					max = Mathf.Min(max, bildschirm - FensterRand);
				}
			}
			return Mathf.Max(max, 3f * Zelle);
		}

		private float Spielraum => Mathf.Max(0f, _inhaltH - _sichtH);

		private void Anwenden()
		{
			_sichtH = Mathf.Min(_inhaltH, HoechsteSichtHoehe());
			bool mitBalken = _inhaltH > _sichtH + 0.5f;
			float breite = _inhaltB + (mitBalken ? (BalkenAbstand + BalkenBreite) : 0f);
			Vector2 soll = new Vector2(breite, _sichtH);
			if (soll != _zuletztGesetzt)
			{
				// Only touch on change - otherwise the layout rebuilds every frame.
				_zuletztGesetzt = soll;
				_rahmen.sizeDelta = soll;
				_layout.minWidth = breite;
				_layout.preferredWidth = breite;
				_layout.minHeight = _sichtH;
				_layout.preferredHeight = _sichtH;
			}
			if (!_inhaltHatFitter)
			{
				Vector2 inhaltSoll = new Vector2(_inhaltB, _inhaltH);
				if (_inhalt.sizeDelta != inhaltSoll)
				{
					_inhalt.sizeDelta = inhaltSoll;
				}
			}
			_oben = Mathf.Clamp(_oben, 0f, Spielraum);
			Vector2 lage = new Vector2(0f, _oben);
			if (_inhalt.anchoredPosition != lage)
			{
				_inhalt.anchoredPosition = lage;
			}
			if (_balken != null)
			{
				if (_balken.gameObject.activeSelf != mitBalken)
				{
					_balken.gameObject.SetActive(mitBalken);
				}
				if (mitBalken)
				{
					_balkenRt.anchoredPosition = new Vector2(_inhaltB + BalkenAbstand, 0f);
					_balkenRt.sizeDelta = new Vector2(BalkenBreite, _sichtH);
					_balkenWirdGesetzt = true;
					_balken.size = Mathf.Clamp01(_sichtH / _inhaltH);
					_balken.SetValueWithoutNotify((Spielraum > 0f) ? (_oben / Spielraum) : 0f);
					_balkenWirdGesetzt = false;
				}
			}
		}

		/// <summary>Scroll by whole rows; always ends on a row boundary.</summary>
		private void Rollen(int richtung, int zeilen)
		{
			float ziel = Mathf.Round(_oben / Zelle) * Zelle + richtung * zeilen * Zelle;
			_oben = Mathf.Clamp(ziel, 0f, Spielraum);
			Anwenden();
		}

		public void OnScroll(PointerEventData eventData)
		{
			float d = eventData.scrollDelta.y;
			if (Mathf.Approximately(d, 0f))
			{
				return;
			}
			Rollen((d > 0f) ? (-1) : 1, MainPlugin.QuestCaseRaste.Value);
		}

		/// <summary>If you drag an item to the top or bottom
		/// edge, the window scrolls along - otherwise you couldn't reach
		/// the rows outside the section when dropping.</summary>
		private void KanteBeimZiehen()
		{
			if (Time.unscaledTime < _naechsteKante || Spielraum <= 0f)
			{
				return;
			}
			ItemUiContext ui = ItemUiContext.Instance;
			if (ui == null || ui._dragItemContext == null)
			{
				return;
			}
			Camera kamera = (_leinwand == null || _leinwand.renderMode == RenderMode.ScreenSpaceOverlay) ? null : _leinwand.worldCamera;
			if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(_rahmen, Input.mousePosition, kamera, out Vector2 p))
			{
				return;
			}
			Rect r = _rahmen.rect;
			if (p.x < r.xMin || p.x > r.xMax)
			{
				return;
			}
			int richtung = 0;
			if (p.y > r.yMax - KantenBand && p.y < r.yMax + KantenBand)
			{
				richtung = -1;
			}
			else if (p.y < r.yMin + KantenBand && p.y > r.yMin - KantenBand)
			{
				richtung = 1;
			}
			if (richtung != 0)
			{
				_naechsteKante = Time.unscaledTime + KantenTakt;
				Rollen(richtung, 1);
			}
		}

		/// <summary>Plain vertical scrollbar made of Unity building blocks.
		/// Deliberately built by hand instead of copied from a game bar: a
		/// copy carries over the state of its original (hidden,
		/// events), this one has no surprises.</summary>
		private Scrollbar BalkenBauen()
		{
			GameObject balken = new GameObject("Rollbalken", Il2CppType.Of<RectTransform>());
			_balkenRt = (RectTransform)balken.transform;
			_balkenRt.SetParent(_rahmen, false);
			_balkenRt.anchorMin = new Vector2(0f, 1f);
			_balkenRt.anchorMax = new Vector2(0f, 1f);
			_balkenRt.pivot = new Vector2(0f, 1f);
			Image grund = balken.AddComponent<Image>();
			grund.color = new Color(1f, 1f, 1f, 0.06f);

			GameObject bahn = new GameObject("Bahn", Il2CppType.Of<RectTransform>());
			RectTransform bahnRt = (RectTransform)bahn.transform;
			bahnRt.SetParent(_balkenRt, false);
			bahnRt.anchorMin = Vector2.zero;
			bahnRt.anchorMax = Vector2.one;
			bahnRt.offsetMin = Vector2.zero;
			bahnRt.offsetMax = Vector2.zero;

			GameObject griff = new GameObject("Griff", Il2CppType.Of<RectTransform>());
			RectTransform griffRt = (RectTransform)griff.transform;
			griffRt.SetParent(bahnRt, false);
			griffRt.offsetMin = Vector2.zero;
			griffRt.offsetMax = Vector2.zero;
			Image griffBild = griff.AddComponent<Image>();
			griffBild.color = new Color(0.78f, 0.78f, 0.72f, 0.55f);

			Scrollbar sb = balken.AddComponent<Scrollbar>();
			sb.handleRect = griffRt;
			sb.targetGraphic = griffBild;
			sb.direction = Scrollbar.Direction.TopToBottom;
			sb.numberOfSteps = 0;
			// Navigation is a wrapper object here, "default" would be null.
			Navigation keine = sb.navigation;
			keine.mode = Navigation.Mode.None;
			sb.navigation = keine;
			sb.onValueChanged.AddListener((UnityEngine.Events.UnityAction<float>)(Action<float>)BalkenBewegt);
			balken.SetActive(false);
			return sb;
		}

		private void BalkenBewegt(float wert)
		{
			if (_balkenWirdGesetzt)
			{
				return;
			}
			_oben = Mathf.Clamp01(wert) * Spielraum;
			Anwenden();
		}
	}
}
