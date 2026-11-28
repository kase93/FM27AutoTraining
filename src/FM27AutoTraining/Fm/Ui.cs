using System;
using System.Collections.Generic;
using BepInEx.Logging;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace Fm27AutoTraining.Fm;

internal static class Ui
{
	/// <summary>Right inset shared by the CYCLE "+" and the row "×" so they line up.</summary>
	private const float RowRightGutter = 14f;

	/// <summary>Horizontal padding inside a cycle row: the "×" sits that far from the row edge.</summary>
	private const float RowInset = 5f;

	/// <summary>Weeks a cycle can hold: the panel is sized for this many rows.</summary>
	private const int MaxSlots = 12;

	private static readonly Color Clear = new Color(0f, 0f, 0f, 0f);

	private static readonly Color Surface = new Color(0.078f, 0.094f, 0.114f, 1f);

	private static readonly Color Surface2 = new Color(0.106f, 0.125f, 0.149f, 1f);

	private static readonly Color HoverBg = new Color(0.145f, 0.169f, 0.2f, 1f);

	private static readonly Color Line = new Color(0.157f, 0.176f, 0.2f, 1f);

	private static readonly Color Ink = new Color(0.878f, 0.906f, 0.937f, 1f);

	private static readonly Color InkDim = new Color(0.604f, 0.663f, 0.722f, 1f);

	private static readonly Color InkFaint = new Color(0.451f, 0.51f, 0.569f, 1f);

	private static readonly Color Accent = new Color(0.18f, 0.404f, 0.318f, 1f);

	private static readonly Color AccentHover = new Color(0.227f, 0.498f, 0.396f, 1f);

	private static readonly Color Danger = new Color(0.706f, 0.427f, 0.376f, 1f);

	private static ManualLogSource? _log;

	private static VisualElement? _host;

	private static VisualElement? _icon;

	private static VisualElement? _panel;

	private static Label? _status;

	private static VisualElement? _list;

	private static TextField? _date;

	private static Button? _dateBtn;

	private static VisualElement? _months;

	private static bool _monthsBuilt;

	private static Button? _autoButton;

	private static Label? _empty;

	private static readonly Dictionary<TeamRole, Button> Tabs = new Dictionary<TeamRole, Button>();

	private static int _picker = -1;

	private static VisualElement? _navItem;

	private static int _dockTries;

	private static bool _dockDiagnosed;

	private static TeamRole _role = TeamRole.Main;

	private static float _nextAttach;

	private static bool _loggedAttach;
	private static bool _open;

	private static string _listSignature = "";

	public static Action<bool>? OnRun;

	public static Action? OnSeason;

	public static Action? OnStop;

	public static Action? OnSelectionChanged;

	public static Func<string>? Status;

	public static Func<List<string>>? Library;

	private static readonly string[] NavWords = new string[12]
	{
		"portal", "squad", "tactics", "recruitment", "training", "club", "transfers", "finances", "career", "club vision",
		"scouting", "fixtures"
	};

	public static void Configure(ManualLogSource log)
	{
		_log = log;
	}

	public static void Tick()
	{
		try
		{
			if (Time.unscaledTime < _nextAttach) return;
			_nextAttach = Time.unscaledTime + 1f;

			if (!InCareer())
			{
				Detach();
				return;
			}

			TryDock();
			if (!Alive(_navItem))
			{
				if (_panel != null) _panel.style.display = DisplayStyle.None;
				return;
			}

			if (_panel != null && _panel.panel != null)
			{
				_panel.style.display = _open ? DisplayStyle.Flex : DisplayStyle.None;
				Refresh();
				return;
			}

			_host = FindHost();
			if (_host == null) return;
			if (!Alive(_panel)) BuildPanel();
			if (_panel.panel == null)
			{
				_panel.RemoveFromHierarchy();
				_host.Add(_panel);
			}
			_panel.style.display = _open ? DisplayStyle.Flex : DisplayStyle.None;
			Refresh();
			if (!_loggedAttach)
			{
				_loggedAttach = true;
				_log?.LogInfo("[Ui] AT button placed on the training screen");
			}
		}
		catch (Exception ex)
		{
			_log?.LogWarning("[Ui] " + ex.GetType().Name + ": " + ex.Message);
		}
	}

	private static bool InCareer()
	{
		try
		{
			if (!Bind.Ensure(out string _))
			{
				return false;
			}
			return Bind.TypeName(Bind.Get("game.GameCurrentManagerClubTeam")) == "FM.UI.TeamReference";
		}
		catch
		{
			return false;
		}
	}

	private static void Detach()
	{
		if (_panel == null && _icon == null && _navItem == null)
		{
			return;
		}
		try
		{
			VisualElement? panel = _panel;
			if (panel != null)
			{
				panel.RemoveFromHierarchy();
			}
		}
		catch
		{
		}
		try
		{
			VisualElement? icon = _icon;
			if (icon != null)
			{
				icon.RemoveFromHierarchy();
			}
		}
		catch
		{
		}
		try
		{
			VisualElement? navItem = _navItem;
			if (navItem != null)
			{
				((VisualElement)navItem).RemoveFromHierarchy();
			}
		}
		catch
		{
		}
		_panel = null;
		_icon = null;
		_navItem = null;
		_status = null;
		_list = null;
		_date = null;
		_autoButton = null;
		_empty = null;
		_host = null;
		Tabs.Clear();
		_picker = -1;
		_navItem = null;
		// The month popup and its button belong to the removed panel: rebuilding must start from scratch.
		_months = null;
		_monthsBuilt = false;
		_dateBtn = null;
		_loggedAttach = false;
		_open = false;
		_dockTries = 0;
		_dockDiagnosed = false;
		_listSignature = "";
		ManualLogSource? log = _log;
		if (log != null)
		{
			log.LogInfo((object)"[Ui] not in a career: interface removed");
		}
	}

	/// <summary>The button only lives on the training screen, next to the title.</summary>
	private static void TryDock()
	{
		try
		{
			if (Alive(_navItem)) return;
			_navItem = null;

			foreach (VisualElement root in AllRoots())
			{
				// The "Training Schedule" heading is #title-link-button inside the
				// #TrainingOverviewCalendar tile. Its text is drawn by a native element that
				// is NOT a TextElement, so a text search never finds it: anchor it by name.
				VisualElement? tile = ByName(root, "TrainingOverviewCalendar");
				VisualElement? head = tile != null ? ByName(tile, "title-link-button") : null;
				if (head == null) head = FindTextLike(root, "training schedule", 48);
				if (head == null) continue;

				Color ink = NavInk(head);
				float size = NavSize(head);
				try
				{
					if (head.ChildCount(false) > 0)
					{
						VisualElement inner = head[0];
						Color c = inner.resolvedStyle.color;
						if (c.a > 0.05f) ink = c;
						float f = inner.resolvedStyle.fontSize;
						if (f > 6f && f < 26f) size = f;
					}
				}
				catch { }
				VisualElement host = head.parent ?? root;
				try
				{
					// The title lives in a single-line container: a column layout would drop the item below it.
					if (host.resolvedStyle.flexDirection != FlexDirection.Row && host.resolvedStyle.flexDirection != FlexDirection.RowReverse)
						host.style.flexDirection = FlexDirection.Row;
				}
				catch { }

				VisualElement item = new VisualElement();
				item.name = "fm27autotraining-item";
				// Same box height as the heading link, so both baselines line up.
				float boxH = head.resolvedStyle.height > 1f ? head.resolvedStyle.height : 16f;
				item.style.height = boxH;
				item.style.alignSelf = Align.Center;
				item.style.paddingLeft = 2f;
				item.style.paddingRight = 2f;
				item.style.flexGrow = 0f;
				item.style.flexShrink = 0f;
				item.style.marginLeft = StyleKeyword.Auto;   // far right of the row, mirroring the heading on the left
				item.style.marginRight = 0f;
				item.style.marginTop = 0f;
				item.style.marginBottom = 0f;
				item.style.justifyContent = Justify.Center;
				item.style.alignItems = Align.Center;
				item.style.backgroundColor = Clear;

				Label glyph = new Label("AutoTraining");
				glyph.pickingMode = PickingMode.Ignore;
				// Take the heading's own font asset, size, weight and spacing: the bold look of
				// "Training Schedule" comes from the font face itself, not from -unity-font-style.
				try
				{
					if (head.ChildCount(false) > 0)
					{
						VisualElement inner = head[0];
						try { glyph.style.unityFontDefinition = inner.resolvedStyle.unityFontDefinition; }
						catch { try { Font f = inner.resolvedStyle.unityFont; if (f != null) glyph.style.unityFont = f; } catch { } }
						glyph.style.unityFontStyleAndWeight = inner.resolvedStyle.unityFontStyleAndWeight;
						glyph.style.letterSpacing = inner.resolvedStyle.letterSpacing;
					}
				}
				catch { }
				glyph.style.fontSize = size;
				if (head.ChildCount(false) == 0) glyph.style.unityFontStyleAndWeight = FontStyle.Bold;
				glyph.style.color = ink;
				glyph.style.unityTextAlign = TextAnchor.MiddleCenter;
				glyph.style.height = boxH;
				glyph.style.marginTop = 0f;
				glyph.style.marginBottom = 0f;
				glyph.style.marginLeft = 0f;
				glyph.style.marginRight = 0f;
				glyph.style.paddingTop = 0f;
				glyph.style.paddingBottom = 0f;
				item.Add(glyph);

				VisualElement underline = new VisualElement();
				underline.pickingMode = PickingMode.Ignore;
				underline.style.position = Position.Absolute;
				underline.style.left = 0f;
				underline.style.right = 0f;
				underline.style.bottom = 0f;
				underline.style.height = 1.5f;
				underline.style.backgroundColor = ink;
				underline.style.display = DisplayStyle.Flex;   // always underlined, like the heading
				item.Add(underline);

				Click(item, TogglePanel);
				Brighten(item, glyph, underline, ink);

				int at = IndexOf(host, head);
				if (at < 0) host.Add(item);
				else host.Insert(at + 1, item);

				_navItem = item;
				_open = false;
				_log?.LogInfo("[Ui] AutoTraining item placed next to the Training Schedule title (" + head.GetType().Name + " #" + (head.name ?? "?") + ", size " + size.ToString("0.#") + ")");
				return;
			}

			if (++_dockTries % 20 == 0 && !_dockDiagnosed)
			{
				_dockDiagnosed = true;
				List<VisualElement> roots = AllRoots();
				_log?.LogWarning("[Ui] training screen (Training Schedule title) not found among " + roots.Count + " UI roots");
				DumpTree(roots);
			}
		}
		catch (Exception e)
		{
			_log?.LogWarning("[Ui] could not dock on the training screen: " + e.GetType().Name + ": " + e.Message);
		}
	}

	/// <summary>First element whose text contains the string (case-insensitive).</summary>
	private static VisualElement? FindTextLike(VisualElement node, string text, int depth)
	{
		try
		{
			if (depth < 0) return null;
			string own = TextOf(node);
			if (!string.IsNullOrEmpty(own) && own.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0) return node;
			int count = node.ChildCount(false);
			for (int i = 0; i < count; i++)
			{
				VisualElement? found = FindTextLike(node[i], text, depth - 1);
				if (found != null) return found;
			}
		}
		catch { }
		return null;
	}

	private static VisualElement? ByName(VisualElement node, string name)
	{
		try
		{
			if (node.name == name) return node;
			int count = node.ChildCount(false);
			for (int i = 0; i < count; i++)
			{
				VisualElement? found = ByName(node[i], name);
				if (found != null) return found;
			}
		}
		catch { }
		return null;
	}

	private static VisualElement? FindText(VisualElement node, string text, int depth)
	{
		try
		{
			if (depth < 0) return null;
			if (TextOf(node) == text) return node;
			int count = node.ChildCount(false);
			for (int i = 0; i < count; i++)
			{
				VisualElement? found = FindText(node[i], text, depth - 1);
				if (found != null) return found;
			}
		}
		catch { }
		return null;
	}

	private static string Names(VisualElement node)
	{
		string text = "";
		try
		{
			int count = node.ChildCount(false);
			for (int i = 0; i < count && i < 12; i++)
				text += (i == 0 ? "" : ", ") + (node[i].name ?? node[i].GetType().Name);
		}
		catch { }
		return text;
	}

	/// <summary>Dumps the UI tree to a file: used to debug the docking without guessing.</summary>
	private static void DumpTree(List<VisualElement> roots)
	{
		try
		{
			System.Text.StringBuilder text = new System.Text.StringBuilder();
			text.AppendLine("# FM27 UI dump · " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
			int budget = 12000;
			for (int i = 0; i < roots.Count; i++)
			{
				VisualElement root = roots[i];
				text.AppendLine("# root " + i + " · " + Math.Round(root.layout.width) + "x" + Math.Round(root.layout.height));
				budget = DumpNode(root, 0, text, budget);
			}
			string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fm27settraining");
			System.IO.Directory.CreateDirectory(folder);
			string path = System.IO.Path.Combine(folder, "ui-dump.txt");
			System.IO.File.WriteAllText(path, text.ToString());
			_log?.LogInfo("[Ui] UI tree dumped to " + path);
		}
		catch (Exception e) { _log?.LogWarning("[Ui] could not dump the tree: " + e.GetType().Name + ": " + e.Message); }
	}

	private static int DumpNode(VisualElement node, int depth, System.Text.StringBuilder text, int budget)
	{
		if (node == null || budget <= 0 || depth > 36) return budget;

		try
		{
			string name = node.name ?? "";
			string classes = "";
			var list = node.GetClassesForIteration();
			if (list != null)
			{
				for (int i = 0; i < list.Count; i++)
					classes += (i == 0 ? "" : ".") + list[i];
			}

			string content = "";
			TextElement? label = (node is TextElement) ? (TextElement)node : null;
			if (label != null && !string.IsNullOrEmpty(label.text))
				content = label.text.Replace(((char)10).ToString(), " ").Replace(((char)13).ToString(), "").Trim();

			Rect rect = node.layout;
			text.AppendLine(new string(' ', depth * 2) +
				"[" + node.GetType().Name + "]" +
				(name.Length > 0 ? " #" + name : "") +
				(classes.Length > 0 ? " ." + classes : "") +
				" (" + Math.Round(rect.x) + "," + Math.Round(rect.y) + " " + Math.Round(rect.width) + "x" + Math.Round(rect.height) + ")" +
				(content.Length > 0 ? " «" + content + "»" : ""));

			budget--;
			int count = node.ChildCount(false);
			for (int i = 0; i < count; i++)
				budget = DumpNode(node[i], depth + 1, text, budget);
		}
		catch { }

		return budget;
	}

	private static VisualElement? FindNavBar(VisualElement node, int depth, int budget, out VisualElement? club)
	{
		club = null;
		if (budget <= 0 || depth > 16)
		{
			return null;
		}
		int num = 0;
		VisualElement val = null;
		int num2 = node.ChildCount(false);
		for (int i = 0; i < num2; i++)
		{
			VisualElement val2 = node[i];
			string text = TextOf(val2);
			if (text != null)
			{
				if (text == "club")
				{
					val = val2;
					num++;
				}
				else if (Array.IndexOf<string>(NavWords, text) >= 0)
				{
					num++;
				}
			}
		}
		if (num >= 4 && val != null)
		{
			club = val;
			return node;
		}
		for (int j = 0; j < num2; j++)
		{
			VisualElement val3 = node[j];
			if (val3 != null)
			{
				VisualElement club2;
				VisualElement val4 = FindNavBar(val3, depth + 1, budget - 1, out club2);
				if (val4 != null)
				{
					club = club2;
					return val4;
				}
			}
		}
		return null;
	}

	private static VisualElement? NearestButton(VisualElement element)
	{
		VisualElement val = element;
		for (int i = 0; i < 3; i++)
		{
			if (val == null)
			{
				break;
			}
			if (val is Button)
			{
				return val;
			}
			val = val.parent;
		}
		return element;
	}

	private static int IndexOf(VisualElement parent, VisualElement child)
	{
		for (int i = 0; i < parent.ChildCount(false); i++)
		{
			if (parent[i] == child)
			{
				return i;
			}
		}
		return -1;
	}

	private static string? TextOf(VisualElement element)
	{
		try
		{
			Button val = (Button)(object)((element is Button) ? element : null);
			if (val != null && !string.IsNullOrWhiteSpace(((TextElement)val).text))
			{
				return ((TextElement)val).text.Trim().ToLowerInvariant();
			}
			TextElement val2 = (TextElement)(object)((element is TextElement) ? element : null);
			if (val2 != null && !string.IsNullOrWhiteSpace(val2.text))
			{
				return val2.text.Trim().ToLowerInvariant();
			}
			for (int i = 0; i < element.ChildCount(false) && i < 2; i++)
			{
				VisualElement obj = element[i];
				TextElement val3 = (TextElement)(object)((obj is TextElement) ? obj : null);
				if (val3 != null && !string.IsNullOrWhiteSpace(val3.text))
				{
					return val3.text.Trim().ToLowerInvariant();
				}
			}
		}
		catch
		{
		}
		return null;
	}

	private static void CopyClasses(VisualElement source, VisualElement target)
	{
		try
		{
			var classesForIteration = source.GetClassesForIteration();
			int num = classesForIteration?.Count ?? 0;
			for (int i = 0; i < num; i++)
			{
				string text = classesForIteration[i];
				if (!string.IsNullOrEmpty(text) && !text.Contains("active") && !text.Contains("selected") && !text.Contains("current"))
				{
					target.AddToClassList(text);
				}
			}
		}
		catch (Exception ex)
		{
			ManualLogSource? log = _log;
			if (log != null)
			{
				log.LogWarning((object)("[Ui] classes: " + ex.GetType().Name + ": " + ex.Message));
			}
		}
	}

	private static void Refresh()
	{
		if (_panel == null || (int)_panel.style.display.value != 0)
		{
			return;
		}
		if (_status != null && Status != null)
		{
			((TextElement)_status).text = Status();
		}
		List<string> list = Library?.Invoke() ?? new List<string>();
		List<string> values = Selection.Slots(_role);
		string[] obj = new string[5]
		{
			_role.ToString(),
			"|",
			null,
			null,
			null
		};
		int month = list.Count;
		obj[2] = month.ToString();
		obj[3] = "|";
		obj[4] = string.Join(",", values);
		if (string.Concat(obj) != _listSignature)
		{
			RebuildList(list);
		}

		_autoButtonText();
	}

	private static void TogglePanel()
	{
		try
		{
			if (_panel != null)
			{
				_open = !_open;
				_panel.style.display = _open ? DisplayStyle.Flex : DisplayStyle.None;
				Refresh();
			}
		}
		catch
		{
		}
	}

	private static void BuildPanel()
	{
		_panel = new VisualElement
		{
			name = "fm27settraining-panel"
		};
		_panel.style.position = (Position)1;
		_panel.style.left = 18f;
		_panel.style.top = 96f;
		_panel.style.width = 336f;
		_panel.style.paddingLeft = 14f;
		_panel.style.paddingRight = 14f;
		_panel.style.paddingTop = 12f;
		_panel.style.paddingBottom = 12f;
		_panel.style.backgroundColor = Surface;
		Border(_panel, Line, 1f);
		Round(_panel, 10f);
		_panel.style.display = (DisplayStyle)1;
		VisualElement val = Row();
		val.style.marginBottom = 8f;
		Label val2 = new Label("AUTO TRAINING");
		((VisualElement)val2).style.color = Ink;
		((VisualElement)val2).style.fontSize = 12f;
		((VisualElement)val2).style.letterSpacing = 0.6f;
		((VisualElement)val2).style.unityFontStyleAndWeight = (FontStyle)1;
		((VisualElement)val2).style.flexGrow = 1f;
		((VisualElement)val2).style.unityTextAlign = (TextAnchor)3;
		val.Add((VisualElement)(object)val2);
		Button val3 = Square("×", delegate
		{
			TogglePanel();
		}, InkDim);
		((VisualElement)val3).style.marginRight = 0f;
		val.Add((VisualElement)(object)val3);
		_panel.Add(val);
		_panel.Add(Divider());
		VisualElement val4 = Row();
		val4.style.marginTop = 8f;
		TeamRole[] array = new TeamRole[3]
		{
			TeamRole.Main,
			TeamRole.Reserve,
			TeamRole.Youth
		};
		foreach (TeamRole teamRole in array)
		{
			TeamRole r = teamRole;
			Button val5 = Pill(TabLabel(teamRole), delegate
			{
				_role = r;
				_picker = -1;
				_listSignature = "";
				Refresh();
			});
			val4.Add((VisualElement)(object)val5);
			Tabs[teamRole] = val5;
		}
		_panel.Add(val4);
		VisualElement val6 = Row();
		val6.style.marginTop = 10f;
		val6.style.marginBottom = 2f;
		val6.style.alignItems = Align.Center;
		Label val65 = new Label("CYCLE");
		((VisualElement)val65).style.color = InkFaint;
		((VisualElement)val65).style.fontSize = 9f;
		((VisualElement)val65).style.letterSpacing = 0.8f;
		((VisualElement)val65).style.flexGrow = 1f;
		val6.Add((VisualElement)(object)val65);
		Button add = Square("+", AddSlotFromLibrary, Accent);
		((VisualElement)add).style.marginRight = RowRightGutter + RowInset;   // lands exactly over the row "×"
		val6.Add((VisualElement)(object)add);
		_panel.Add(val6);

		// A plain container, not a ScrollView: the panel grows to 12 weeks and both the header "+" and the
		// row "×" live on the same width, so they line up by construction (a scrollbar used to shift them).
		VisualElement val7 = new VisualElement();
		((VisualElement)val7).style.marginBottom = 6f;
		_list = val7;
		_panel.Add(val7);
		_empty = new Label("");
		((VisualElement)_empty).style.color = InkFaint;
		((VisualElement)_empty).style.fontSize = 10f;
		((VisualElement)_empty).style.whiteSpace = (WhiteSpace)0;
		_panel.Add((VisualElement)(object)_empty);
		_panel.Add(Divider());
		VisualElement val8 = Row();
		val8.style.marginTop = 8f;
		Label val9 = new Label("ANNUAL REFILL");
		((VisualElement)val9).style.color = InkFaint;
		((VisualElement)val9).style.fontSize = 9f;
		((VisualElement)val9).style.letterSpacing = 0.8f;
		((VisualElement)val9).style.unityTextAlign = (TextAnchor)3;
		((VisualElement)val9).style.flexGrow = 1f;
		val8.Add((VisualElement)(object)val9);
		_dateBtn = new Button
		{
			text = MonthLabel()
		};
		((VisualElement)_dateBtn).name = "fm27settraining-month";
		((VisualElement)_dateBtn).style.width = 66f;
		((VisualElement)_dateBtn).style.height = 22f;
		((VisualElement)_dateBtn).style.marginRight = 8f;
		((VisualElement)_dateBtn).style.fontSize = 10f;
		((VisualElement)_dateBtn).style.color = Ink;
		((VisualElement)_dateBtn).style.backgroundColor = Surface2;
		((VisualElement)_dateBtn).style.borderTopWidth = 1f;
		((VisualElement)_dateBtn).style.borderBottomWidth = 1f;
		((VisualElement)_dateBtn).style.borderLeftWidth = 1f;
		((VisualElement)_dateBtn).style.borderRightWidth = 1f;
		((VisualElement)_dateBtn).style.borderTopColor = Line;
		((VisualElement)_dateBtn).style.borderBottomColor = Line;
		((VisualElement)_dateBtn).style.borderLeftColor = Line;
		((VisualElement)_dateBtn).style.borderRightColor = Line;
		Round((VisualElement)(object)_dateBtn, 5f);
		Hover((VisualElement)(object)_dateBtn, Surface2, HoverBg);
		Click((VisualElement)(object)_dateBtn, ToggleMonths);
		val8.Add((VisualElement)(object)_dateBtn);
		Button val10 = new Button
		{
			text = ""
		};
		((VisualElement)val10).name = "fm27settraining-auto";
		((VisualElement)val10).style.height = 22f;
		((VisualElement)val10).style.minWidth = 74f;
		((VisualElement)val10).style.fontSize = 10f;
		((VisualElement)val10).style.color = InkDim;
		((VisualElement)val10).style.backgroundColor = Surface2;
		((VisualElement)val10).style.borderTopWidth = 0f;
		((VisualElement)val10).style.borderBottomWidth = 0f;
		((VisualElement)val10).style.borderLeftWidth = 0f;
		((VisualElement)val10).style.borderRightWidth = 0f;
		Round((VisualElement)(object)val10, 5f);
		Hover((VisualElement)(object)val10, Surface2, HoverBg);
		Click((VisualElement)(object)val10, delegate
		{
			Selection.Auto = !Selection.Auto;
			Selection.Save();
			OnSelectionChanged?.Invoke();
			_autoButtonText();
		});
		_autoButton = val10;
		val8.Add((VisualElement)(object)val10);
		_autoButtonText();
		_panel.Add(val8);
		_months = new VisualElement();
		((VisualElement)_months).style.display = (DisplayStyle)1;
		((VisualElement)_months).style.flexDirection = (FlexDirection)1;
		((VisualElement)_months).style.flexWrap = (Wrap)1;
		((VisualElement)_months).style.marginTop = 6f;
		_panel.Add((VisualElement)(object)_months);
		VisualElement val11 = Row();
		val11.style.marginTop = 10f;
		VisualElement val12 = Action("Apply", Accent, AccentHover, delegate
		{
			OnRun?.Invoke(obj: false);
		});
		val11.Add(val12);
		_panel.Add(val11);
		_status = new Label("");
		((VisualElement)_status).style.color = InkFaint;
		((VisualElement)_status).style.fontSize = 10f;
		((VisualElement)_status).style.marginTop = 8f;
		((VisualElement)_status).style.whiteSpace = (WhiteSpace)0;
		_panel.Add((VisualElement)(object)_status);
	}

	private static void RebuildList(List<string> library)
	{
		if (_list == null)
		{
			return;
		}
		_list.Clear();
		List<string> list = Selection.Slots(_role);
		_listSignature = _role.ToString() + "|" + library.Count + "|" + string.Join(",", list);
		for (int i = 0; i < list.Count; i++)
		{
			int index = i;
			VisualElement val = Row();
			val.style.marginBottom = 3f;
			val.style.backgroundColor = Surface2;
			Round(val, 6f);
			val.style.paddingLeft = 5f;
			val.style.paddingRight = RowInset;
			val.style.paddingTop = 2f;
			val.style.paddingBottom = 2f;
			Label val2 = new Label((i + 1).ToString());
			((VisualElement)val2).style.color = InkFaint;
			((VisualElement)val2).style.fontSize = 9f;
			((VisualElement)val2).style.width = 14f;
			((VisualElement)val2).style.unityTextAlign = (TextAnchor)4;
			val.Add((VisualElement)(object)val2);
			Button value = new Button
			{
				text = list[i]
			};
			((VisualElement)value).style.height = 22f;
			((VisualElement)value).style.flexGrow = 1f;
			((VisualElement)value).style.marginLeft = 4f;
			((VisualElement)value).style.marginRight = 2f;
			((VisualElement)value).style.fontSize = 11f;
			((VisualElement)value).style.color = Ink;
			((VisualElement)value).style.backgroundColor = Clear;
			((VisualElement)value).style.borderTopWidth = 0f;
			((VisualElement)value).style.borderBottomWidth = 0f;
			((VisualElement)value).style.borderLeftWidth = 0f;
			((VisualElement)value).style.borderRightWidth = 0f;
			((VisualElement)value).style.unityTextAlign = TextAnchor.MiddleLeft;
			Hover((VisualElement)value, Clear, HoverBg);
			Click((VisualElement)value, delegate
			{
				_picker = (_picker == index) ? -1 : index;
				_listSignature = "";
				Refresh();
			});
			val.Add((VisualElement)value);
			Button val7 = Square("×", delegate
			{
				Selection.RemoveSlot(_role, index);
				_listSignature = "";
				Refresh();
				OnSelectionChanged?.Invoke();
			}, Danger);
			((VisualElement)val7).style.marginRight = RowRightGutter;
			val.Add((VisualElement)(object)val7);
			_list.Add(val);

			if (_picker == index && library.Count > 0)
			{
				VisualElement box = new VisualElement();
				box.style.backgroundColor = Surface;
				box.style.marginLeft = 18f;
				box.style.marginRight = RowRightGutter + RowInset;
				box.style.marginTop = 2f;
				box.style.marginBottom = 4f;
				box.style.paddingTop = 4f;
				box.style.paddingBottom = 4f;
				Border(box, Line, 1f);
				Round(box, 6f);

				for (int k = 0; k < library.Count; k++)
				{
					string option = library[k];
					bool current = option == list[i];
					Button row2 = new Button
					{
						text = option
					};
					((VisualElement)row2).style.height = 20f;
					((VisualElement)row2).style.fontSize = 11f;
					((VisualElement)row2).style.color = current ? Ink : InkDim;
					((VisualElement)row2).style.backgroundColor = current ? Accent : Clear;
					((VisualElement)row2).style.borderTopWidth = 0f;
					((VisualElement)row2).style.borderBottomWidth = 0f;
					((VisualElement)row2).style.borderLeftWidth = 0f;
					((VisualElement)row2).style.borderRightWidth = 0f;
					((VisualElement)row2).style.unityTextAlign = TextAnchor.MiddleLeft;
					((VisualElement)row2).style.paddingLeft = 8f;
					Hover((VisualElement)row2, current ? Accent : Clear, HoverBg);
					Click((VisualElement)row2, delegate
					{
						Selection.SetSlot(_role, index, option);
						_picker = -1;
						_listSignature = "";
						Refresh();
						OnSelectionChanged?.Invoke();
					});
					box.Add((VisualElement)row2);
				}

				_list.Add(box);
			}
		}
		if (_empty != null)
		{
			((TextElement)_empty).text = ((library.Count == 0) ? "reading the game calendars…" : ((list.Count == 0) ? "no weeks in the cycle" : ""));
		}
		HighlightTab();
	}

	/// <summary>Appends a slot with the first schedule of the game: the entry point when the cycle is empty.</summary>
	private static void AddSlotFromLibrary()
	{
		try
		{
			List<string> library = Library?.Invoke() ?? new List<string>();
			if (library.Count == 0) return;

			List<string> list = Selection.Slots(_role);
			if (list.Count >= MaxSlots) return;   // 12 weeks is the ceiling the panel is sized for

			string name = list.Count > 0 && list[list.Count - 1].Length > 0 ? list[list.Count - 1] : library[0];
			Selection.AddSlot(_role, name);
			_listSignature = "";
			Refresh();
			OnSelectionChanged?.Invoke();
		}
		catch (Exception ex)
		{
			_log?.LogWarning("[Ui] could not add the week: " + ex.Message);
		}
	}

	private static void Shift(int index, int direction, List<string> library)
	{
		if (library.Count != 0)
		{
			List<string> list = Selection.Slots(_role);
			if (index >= 0 && index < list.Count)
			{
				int num = library.IndexOf(list[index]);
				int index2 = ((num >= 0) ? ((num + direction + library.Count * 2) % library.Count) : 0);
				Selection.SetSlot(_role, index, library[index2]);
				_listSignature = "";
				Refresh();
				OnSelectionChanged?.Invoke();
			}
		}
	}

	private static void HighlightTab()
	{
		foreach (KeyValuePair<TeamRole, Button> tab in Tabs)
		{
			bool flag = tab.Key == _role;
			((VisualElement)tab.Value).style.backgroundColor = flag ? Accent : Surface2;
			((VisualElement)tab.Value).style.color = flag ? Ink : InkDim;
		}
	}

	private static string TabLabel(TeamRole role)
	{
		return role switch
		{
			TeamRole.Reserve => "B", 
			TeamRole.Youth => "U19", 
			_ => "Main", 
		};
	}

	private static VisualElement Row()
	{
		VisualElement val = new VisualElement();
		val.style.flexDirection = (FlexDirection)2;
		val.style.alignItems = (Align)2;
		return val;
	}

	private static VisualElement Divider()
	{
		VisualElement val = new VisualElement();
		val.style.height = 1f;
		val.style.backgroundColor = Line;
		val.style.marginTop = 8f;
		val.style.marginBottom = 2f;
		return val;
	}

	private static VisualElement Action(string text, Color normal, Color hover, Action clicked)
	{
		Button val = new Button
		{
			text = text
		};
		((VisualElement)val).style.height = 30f;
		((VisualElement)val).style.flexGrow = 1f;
		((VisualElement)val).style.backgroundColor = normal;
		((VisualElement)val).style.color = Ink;
		((VisualElement)val).style.fontSize = 12f;
		((VisualElement)val).style.unityFontStyleAndWeight = (FontStyle)1;
		((VisualElement)val).style.borderTopWidth = 0f;
		((VisualElement)val).style.borderBottomWidth = 0f;
		((VisualElement)val).style.borderLeftWidth = 0f;
		((VisualElement)val).style.borderRightWidth = 0f;
		Round((VisualElement)val, 6f);
		Hover((VisualElement)val, normal, hover);
		Click((VisualElement)val, clicked);
		return (VisualElement)val;
	}

	private static Button Pill(string text, Action clicked)
	{
		Button val = new Button
		{
			text = text
		};
		((VisualElement)val).style.height = 24f;
		((VisualElement)val).style.flexGrow = 1f;
		((VisualElement)val).style.marginRight = 4f;
		((VisualElement)val).style.fontSize = 10f;
		((VisualElement)val).style.color = InkDim;
		((VisualElement)val).style.backgroundColor = Surface2;
		((VisualElement)val).style.borderTopWidth = 0f;
		((VisualElement)val).style.borderBottomWidth = 0f;
		((VisualElement)val).style.borderLeftWidth = 0f;
		((VisualElement)val).style.borderRightWidth = 0f;
		Round((VisualElement)val, 5f);
		Click((VisualElement)val, clicked);
		return val;
	}

	private static Button Square(string glyph, Action clicked, Color ink)
	{
		Button val = new Button
		{
			text = glyph
		};
		((VisualElement)val).style.width = 22f;
		((VisualElement)val).style.height = 20f;
		((VisualElement)val).style.minWidth = 22f;
		((VisualElement)val).style.marginLeft = 2f;
		((VisualElement)val).style.marginRight = 2f;
		((VisualElement)val).style.fontSize = 12f;
		((VisualElement)val).style.color = ink;
		((VisualElement)val).style.backgroundColor = Surface2;
		((VisualElement)val).style.borderTopWidth = 0f;
		((VisualElement)val).style.borderBottomWidth = 0f;
		((VisualElement)val).style.borderLeftWidth = 0f;
		((VisualElement)val).style.borderRightWidth = 0f;
		((VisualElement)val).style.unityTextAlign = (TextAnchor)4;
		Hover((VisualElement)val, Surface2, HoverBg);
		Click((VisualElement)val, clicked);
		return val;
	}

	private static void Click(VisualElement element, Action clicked)
	{
		Action clicked2 = clicked;
		try
		{
			Button val = (Button)(object)((element is Button) ? element : null);
			if (val != null)
			{
				val.clickable.clicked = DelegateSupport.ConvertDelegate<Il2CppSystem.Action>((Delegate)clicked2);
				return;
			}
			((CallbackEventHandler)element).RegisterCallback<ClickEvent>(DelegateSupport.ConvertDelegate<EventCallback<ClickEvent>>((Delegate)(Action<ClickEvent>)delegate
			{
				clicked2();
			}), (TrickleDown)0);
		}
		catch (Exception ex)
		{
			ManualLogSource? log = _log;
			if (log != null)
			{
				log.LogWarning((object)("[Ui] click: " + ex.GetType().Name + ": " + ex.Message));
			}
		}
	}

	private static void Hover(VisualElement element, Color normal, Color hover)
	{
		VisualElement element2 = element;
		try
		{
			((CallbackEventHandler)element2).RegisterCallback<PointerEnterEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerEnterEvent>>((Delegate)(Action<PointerEnterEvent>)delegate
			{
				element2.style.backgroundColor = hover;
			}), (TrickleDown)0);
			((CallbackEventHandler)element2).RegisterCallback<PointerLeaveEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerLeaveEvent>>((Delegate)(Action<PointerLeaveEvent>)delegate
			{
				element2.style.backgroundColor = normal;
			}), (TrickleDown)0);
		}
		catch (Exception ex)
		{
			ManualLogSource? log = _log;
			if (log != null)
			{
				log.LogWarning((object)("[Ui] hover: " + ex.GetType().Name + ": " + ex.Message));
			}
		}
	}

	private static void _autoButtonText()
	{
		if (_autoButton != null)
		{
			((TextElement)_autoButton).text = "auto " + (Selection.Auto ? "✓" : "·");
			((VisualElement)_autoButton).style.color = Selection.Auto ? Ink : InkDim;
			((VisualElement)_autoButton).style.backgroundColor = (Color)(Selection.Auto ? new Color(0.145f, 0.29f, 0.235f, 1f) : Surface2);
		}
	}

	/// <summary>Label of the month picked for the yearly fill.</summary>
	private static string MonthLabel()
	{
		Selection.TryParseDate(Selection.DateText, out int month, out _);
		return MonthName(month) + " · 01";
	}

	private static string MonthName(int month)
	{
		string[] names = { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" };
		if (month < 1 || month > 12) return "JUN";
		return names[month - 1];
	}

	private static void ToggleMonths()
	{
		try
		{
			if (_months == null) return;
			bool hidden = ((VisualElement)_months).style.display.value == DisplayStyle.None;
			if (hidden && !_monthsBuilt)
			{
				_monthsBuilt = true;
				BuildMonths();
			}
			((VisualElement)_months).style.display = hidden ? DisplayStyle.Flex : DisplayStyle.None;
		}
		catch (Exception e) { _log?.LogWarning("[Ui] months: " + e.Message); }
	}

	private static void BuildMonths()
	{
		if (_months == null) return;
		Selection.TryParseDate(Selection.DateText, out int current, out _);

		for (int m = 1; m <= 12; m++)
		{
			int month = m;
			Button pill = Pill(MonthName(month), delegate { PickMonth(month); });
			((VisualElement)pill).style.width = 42f;
			((VisualElement)pill).style.height = 20f;
			((VisualElement)pill).style.marginLeft = 0f;
			((VisualElement)pill).style.marginRight = 4f;
			((VisualElement)pill).style.marginTop = 0f;
			((VisualElement)pill).style.marginBottom = 4f;
			((VisualElement)pill).style.fontSize = 9f;
			if (month == current)
			{
				((VisualElement)pill).style.backgroundColor = Accent;
				((VisualElement)pill).style.color = Ink;
			}
			_months.Add((VisualElement)(object)pill);
		}
	}

	private static void PickMonth(int month)
	{
		Selection.DateText = month.ToString("D2") + "-01";
		Selection.Save();
		if (_dateBtn != null) _dateBtn.text = MonthLabel();
		if (_months != null) ((VisualElement)_months).style.display = DisplayStyle.None;
		OnSelectionChanged?.Invoke();
	}

	/// <summary>Bar text color: inherited from the CLUB item itself (or its parents).</summary>
	private static Color NavInk(VisualElement club)
	{
		try
		{
			Color found;
			if (TryNavColor(club, 0, out found)) return found;

			VisualElement? node = club;
			for (int i = 0; i < 8 && node != null; i++)
			{
				Color color = node.resolvedStyle.color;
				if (color.a > 0.05f) return color;
				node = node.parent;
			}
		}
		catch { }
		return new Color(0.13f, 0.17f, 0.22f, 1f);
	}

	private static bool TryNavColor(VisualElement node, int depth, out Color color)
	{
		color = default(Color);
		if (node == null || depth > 8) return false;

		try
		{
			TextElement? text = node as TextElement;
			if (text != null && !string.IsNullOrEmpty(text.text))
			{
				Color found = node.resolvedStyle.color;
				if (found.a > 0.05f)
				{
					color = found;
					return true;
				}
			}

			int count = node.ChildCount(false);
			for (int i = 0; i < count; i++)
				if (TryNavColor(node[i], depth + 1, out color)) return true;
		}
		catch { }

		return false;
	}

	/// <summary>Bar text font size (resolved by USS).</summary>
	private static float NavSize(VisualElement club)
	{
		try
		{
			float size = club.resolvedStyle.fontSize;
			if (size > 6f && size < 26f) return size;
		}
		catch { }
		return 13f;
	}

	/// <summary>
	/// Underline always visible; on hover the text and the bar go bright, the way the native
	/// heading reacts to the pointer.
	/// </summary>
	private static void Brighten(VisualElement item, VisualElement glyph, VisualElement bar, Color ink)
	{
		Color bright = Bright(ink);
		try
		{
			((CallbackEventHandler)item).RegisterCallback<PointerEnterEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerEnterEvent>>((Delegate)(Action<PointerEnterEvent>)delegate
			{
				glyph.style.color = bright;
				bar.style.backgroundColor = bright;
			}), (TrickleDown)0);
			((CallbackEventHandler)item).RegisterCallback<PointerLeaveEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerLeaveEvent>>((Delegate)(Action<PointerLeaveEvent>)delegate
			{
				glyph.style.color = ink;
				bar.style.backgroundColor = ink;
			}), (TrickleDown)0);
		}
		catch (Exception e) { _log?.LogWarning("[Ui] label hover: " + e.Message); }
	}

	/// <summary>Keeps the hue and pushes the channels up: the same ink, just lit.</summary>
	private static Color Bright(Color ink)
	{
		const float gain = 1.45f;
		return new Color(Mathf.Min(1f, ink.r * gain), Mathf.Min(1f, ink.g * gain),
		                 Mathf.Min(1f, ink.b * gain), ink.a);
	}

	/// <summary>Bar-style hover: only the bottom bar shows (like PORTAL).</summary>
	private static void Underline(VisualElement item, VisualElement bar)
	{
		try
		{
			((CallbackEventHandler)item).RegisterCallback<PointerEnterEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerEnterEvent>>((Delegate)(Action<PointerEnterEvent>)delegate
			{
				bar.style.display = DisplayStyle.Flex;
			}), (TrickleDown)0);
			((CallbackEventHandler)item).RegisterCallback<PointerLeaveEvent>(DelegateSupport.ConvertDelegate<EventCallback<PointerLeaveEvent>>((Delegate)(Action<PointerLeaveEvent>)delegate
			{
				bar.style.display = DisplayStyle.None;
			}), (TrickleDown)0);
		}
		catch (Exception e) { _log?.LogWarning("[Ui] bar hover: " + e.Message); }
	}

	/// <summary>Scrollbars in the palette colors (the native ones are white).</summary>


	private static Color NodeColor(float r, float g, float b)
	{
		return new Color(r, g, b, 1f);
	}

	private static Color Color32ToColor(Color color)
	{
		return color;
	}

	private static void StyleField(TextField field)
	{
		try
		{
			((VisualElement)field).style.backgroundColor = Surface2;
			Border((VisualElement)(object)field, Line, 1f);
			Round((VisualElement)(object)field, 5f);
			PaintDescendants((VisualElement)(object)field, 0);
			VisualElement? input = null;
			int kids = ((VisualElement)field).ChildCount(false);
			for (int i = 0; i < kids && input == null; i++)
			{
				VisualElement kid = ((VisualElement)field)[i];
				var cls = kid.GetClassesForIteration();
				if (cls == null) continue;
				for (int c = 0; c < cls.Count; c++)
					if ((cls[c] ?? "").Contains("text-input")) { input = kid; break; }
			}
			if (input != null)
			{
				input.style.backgroundColor = Surface2;
				input.style.color = Ink;
				input.style.unityTextAlign = TextAnchor.MiddleCenter;
				input.style.fontSize = 11f;
			}
		}
		catch (Exception ex)
		{
			ManualLogSource? log = _log;
			if (log != null)
			{
				log.LogWarning((object)("[Ui] field: " + ex.GetType().Name + ": " + ex.Message));
			}
		}
	}

	private static void PaintDescendants(VisualElement element, int depth)
	{
		if (depth > 3)
		{
			return;
		}
		try
		{
			element.style.backgroundColor = Surface2;
			element.style.color = Ink;
			for (int i = 0; i < element.ChildCount(false); i++)
			{
				VisualElement val = element[i];
				if (val != null)
				{
					if (val is TextElement)
					{
						val.style.color = Ink;
						val.style.fontSize = 11f;
					}
					PaintDescendants(val, depth + 1);
				}
			}
		}
		catch
		{
		}
	}

	private static void Round(VisualElement element, float radius)
	{
		element.style.borderTopLeftRadius = radius;
		element.style.borderTopRightRadius = radius;
		element.style.borderBottomLeftRadius = radius;
		element.style.borderBottomRightRadius = radius;
	}

	private static void Border(VisualElement element, Color color, float width)
	{
		element.style.borderTopWidth = width;
		element.style.borderBottomWidth = width;
		element.style.borderLeftWidth = width;
		element.style.borderRightWidth = width;
		element.style.borderTopColor = color;
		element.style.borderBottomColor = color;
		element.style.borderLeftColor = color;
		element.style.borderRightColor = color;
	}

	private static bool Alive(VisualElement? element)
	{
		try
		{
			return element != null && element.panel != null;
		}
		catch
		{
			return false;
		}
	}

	private static List<VisualElement> AllRoots()
	{
		List<VisualElement> list = new List<VisualElement>();
		try
		{
			foreach (Object item in (Il2CppArrayBase<Object>)(object)Object.FindObjectsByType(Il2CppType.Of<UIDocument>(), (FindObjectsSortMode)0))
			{
				UIDocument val = ((Il2CppObjectBase)item).TryCast<UIDocument>();
				if (!((Object)(object)val == (Object)null) && ((Behaviour)val).isActiveAndEnabled)
				{
					VisualElement rootVisualElement = val.rootVisualElement;
					if (rootVisualElement != null && rootVisualElement.panel != null)
					{
						list.Add(rootVisualElement);
					}
				}
			}
		}
		catch
		{
		}
		return list;
	}

	private static VisualElement? FindHost()
	{
		try
		{
			Il2CppReferenceArray<Object> obj = Object.FindObjectsByType(Il2CppType.Of<UIDocument>(), (FindObjectsSortMode)0);
			VisualElement result = null;
			float num = 0f;
			foreach (Object item in (Il2CppArrayBase<Object>)(object)obj)
			{
				UIDocument val = ((Il2CppObjectBase)item).TryCast<UIDocument>();
				if ((Object)(object)val == (Object)null || !((Behaviour)val).isActiveAndEnabled)
				{
					continue;
				}
				VisualElement rootVisualElement = val.rootVisualElement;
				if (rootVisualElement != null && rootVisualElement.panel != null)
				{
					Rect layout = rootVisualElement.layout;
					float width = layout.width;
					layout = rootVisualElement.layout;
					float num2 = width * layout.height;
					if (!(num2 <= num))
					{
						num = num2;
						result = rootVisualElement;
					}
				}
			}
			return result;
		}
		catch (Exception ex)
		{
			ManualLogSource? log = _log;
			if (log != null)
			{
				log.LogWarning((object)("[Ui] UI root not found: " + ex.GetType().Name + ": " + ex.Message));
			}
			return null;
		}
	}
}
