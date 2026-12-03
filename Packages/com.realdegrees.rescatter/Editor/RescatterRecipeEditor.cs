#nullable enable
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Rescatter
{
  [CustomEditor(typeof(RescatterRecipe))]
  sealed class RescatterRecipeEditor : UnityEditor.Editor
  {
    const string Sheet = "Packages/com.realdegrees.rescatter/Editor/RescatterRecipeEditor.uss";
    const string OwnTextures = "Your own textures";
    const string NoKind = "No kind";
    const string NewKind = "New kind";
    const int ShownGroups = 40, GroupThumbs = 9, KindThumbs = 120, ThumbSize = 48, PreviewSize = 384;

    static readonly Color[] Palette =
    {
      new(0.95f, 0.55f, 0.2f), new(0.3f, 0.65f, 1f), new(0.95f, 0.3f, 0.45f), new(0.55f, 0.85f, 0.3f),
      new(0.75f, 0.45f, 0.95f), new(0.95f, 0.85f, 0.3f), new(0.3f, 0.9f, 0.85f),
    };

    RescatterRecipe Recipe => (RescatterRecipe)target;

    VisualElement _root = null!;
    Label _status = null!;
    VisualElement _stale = null!;
    PartsView _view = null!;
    VisualElement _modes = null!;
    Label _selection = null!;
    VisualElement _assign = null!;
    Label _hover = null!;
    VisualElement _groups = null!;
    VisualElement _kinds = null!;
    VisualElement _layers = null!;
    Image _preview = null!;
    Label _previewNote = null!;
    Label _result = null!;
    VisualElement _previews = null!;
    Label _outputSize = null!;
    Texture2D? _previewTexture;
    Color32[] _previewPixels = Array.Empty<Color32>();
    IVisualElementScheduledItem? _previewJob;

    PieceMap? _map;
    Color32[] _source = Array.Empty<Color32>();
    int[] _kindOf = Array.Empty<int>();
    int[] _groupOf = Array.Empty<int>();
    List<List<int>> _groupList = new();
    readonly Dictionary<int, Texture2D> _thumbs = new();
    readonly List<DropdownField> _sourceFields = new();
    string _kindSignature = "";

    public override VisualElement CreateInspectorGUI()
    {
      _root = new VisualElement();
      _root.AddToClassList("ts");
      var sheet = AssetDatabase.LoadAssetAtPath<StyleSheet>(Sheet);
      if (sheet != null) _root.styleSheets.Add(sheet);

      _root.Add(Header());
      _root.Add(Section("Source", "The texture set to split, and how large one repeat of it is.", SourceBody(), "source"));
      _root.Add(Section("Pieces", "The source cut into pieces by its own colours, and the pieces grouped by shape. Put the " +
                                  "groups that are things lying on the ground (stones, leaves, plants) into kinds: every " +
                                  "piece of a kind is lifted out, and its hole filled with ground from nearby.", PiecesBody(), "pieces"));
      _root.Add(Section("Kinds", "What is lifted out, as parts you can scatter back with the layers below.", KindsBody(), "kinds"));
      _root.Add(Section("Layers", "What is scattered over the clean ground, each layer at its own density: a kind's parts, " +
                                  "or textures of your own.", LayersBody(), "layers"));
      _root.Add(Section("Preview", "The result as it will bake, lit from the upper left. It follows every change.", PreviewBody(), "preview"));
      _root.Add(Section("Output", "The baked layer's tile, resolution and depth.", OutputBody(), "output"));
      _root.Add(BakeBar());

      _root.TrackPropertyValue(serializedObject.FindProperty("BaseAlbedo"), _ => LoadSource());
      _root.TrackPropertyValue(serializedObject.FindProperty("BaseMask"), _ => UpdateStatus());
      _root.TrackPropertyValue(serializedObject.FindProperty("BaseTile"), _ => UpdateStatus());
      _root.TrackPropertyValue(serializedObject.FindProperty("Spread"), _ => Regroup());
      _root.TrackPropertyValue(serializedObject.FindProperty("Kinds"), _ => OnKindsEdited());
      _root.TrackPropertyValue(serializedObject.FindProperty("Layers.Array.size"), _ => RebuildLayers());
      _root.TrackPropertyValue(serializedObject.FindProperty("Layers"), _ => SchedulePreview());
      _root.TrackPropertyValue(serializedObject.FindProperty("Tile"), _ => { UpdateOutputSize(); UpdateLayerHints(); SchedulePreview(); });
      _root.TrackPropertyValue(serializedObject.FindProperty("PixelsPerMetre"), _ => UpdateOutputSize());
      _root.TrackPropertyValue(serializedObject.FindProperty("HeightRangeCm"), _ => SchedulePreview());
      _root.TrackPropertyValue(serializedObject.FindProperty("Seed"), _ => SchedulePreview());
      _root.TrackPropertyValue(serializedObject.FindProperty("KeepInside"), _ => SchedulePreview());

      RebuildKinds();
      RebuildLayers();
      UpdateOutputSize();
      LoadSource();
      ShowBaked();
      return _root;
    }

    void OnEnable() => Undo.undoRedoPerformed += OnUndo;

    void OnDisable()
    {
      Undo.undoRedoPerformed -= OnUndo;
      foreach (var t in _thumbs.Values)
        if (t != null) DestroyImmediate(t);
      _thumbs.Clear();
      if (_previewTexture != null) DestroyImmediate(_previewTexture);
    }

    void OnUndo()
    {
      if (_root == null) return;
      serializedObject.Update();
      RebuildKinds();
      Refresh();
    }

    // ---------------------------------------------------------------- layout

    VisualElement Header()
    {
      var header = new VisualElement();
      header.AddToClassList("ts-header");
      var titles = new VisualElement();
      var title = new Label("Rescatter");
      title.AddToClassList("ts-header__title");
      titles.Add(title);
      var sub = new Label("A ground texture split into the parts lying on it, and baked back at densities of your own.");
      sub.AddToClassList("ts-sub");
      titles.Add(sub);
      header.Add(titles);
      _status = new Label();
      _status.AddToClassList("ts-pill");
      header.Add(_status);
      return header;
    }

    static VisualElement Section(string title, string about, VisualElement body, string key)
    {
      var foldout = new Foldout { text = title, viewDataKey = "ts-section-" + key, value = true };
      foldout.AddToClassList("ts-section");
      var sub = new Label(about);
      sub.AddToClassList("ts-sub");
      foldout.Add(sub);
      foldout.Add(body);
      return foldout;
    }

    static PropertyField Field(SerializedProperty property, string label)
    {
      var field = new PropertyField(property, label);
      field.AddToClassList("ts-field");
      return field;
    }

    static Button IconButton(string icon, string tip, Action click)
    {
      var button = new Button(click) { tooltip = tip };
      button.AddToClassList("ts-icon");
      button.Add(new Image { image = EditorGUIUtility.IconContent(icon).image, pickingMode = PickingMode.Ignore });
      return button;
    }

    VisualElement SourceBody()
    {
      var body = new VisualElement();
      body.Add(Field(serializedObject.FindProperty("BaseAlbedo"), "Albedo"));
      body.Add(Field(serializedObject.FindProperty("BaseNormal"), "Normal"));
      body.Add(Field(serializedObject.FindProperty("BaseMask"), "Mask"));
      body.Add(Field(serializedObject.FindProperty("BaseTile"), "Tile (m)"));
      return body;
    }

    VisualElement PiecesBody()
    {
      var body = new VisualElement();
      _stale = new VisualElement();
      _stale.AddToClassList("ts-banner");
      _stale.Add(new Label("The source changed since it was split. Find the pieces again to see the change."));
      body.Add(_stale);
      var find = new Button(FindPieces) { text = "Find pieces" };
      find.AddToClassList("ts-primary");
      body.Add(find);
      body.Add(Field(serializedObject.FindProperty("Spread"), "Group spread"));

      var bar = new VisualElement();
      bar.AddToClassList("ts-toolbar");
      _modes = new VisualElement();
      _modes.AddToClassList("ts-seg");
      foreach (PartsView.Mode mode in Enum.GetValues(typeof(PartsView.Mode)))
      {
        var m = mode;
        var button = new Button(() => SetMode(m)) { text = m == PartsView.Mode.Parts ? "Pieces" : m.ToString(), name = m.ToString() };
        button.tooltip = m switch
        {
          PartsView.Mode.Parts => "The source with every piece in a kind marked in the kind's colour.",
          PartsView.Mode.Source => "The source as it is.",
          _ => "The ground with the kinds lifted out and the holes filled.",
        };
        _modes.Add(button);
      }
      bar.Add(_modes);
      var fit = new Button(() => _view.ResetZoom()) { text = "Fit", tooltip = "Show the whole source." };
      bar.Add(fit);
      body.Add(bar);

      _view = new PartsView();
      _view.Hovered += OnHovered;
      _view.SelectionChanged += OnSelectionChanged;
      _view.RegisterCallback<KeyDownEvent>(OnKey);
      body.Add(_view);
      _hover = new Label();
      _hover.AddToClassList("ts-hint");
      body.Add(_hover);

      var head = new VisualElement();
      head.AddToClassList("ts-row");
      _selection = new Label();
      _selection.AddToClassList("ts-assign__label");
      head.Add(_selection);
      var all = new Button(() => _view.SelectAllShown()) { text = "Select all", tooltip = "Select every piece (Ctrl+A)." };
      all.AddToClassList("ts-secondary");
      head.Add(all);
      var none = new Button(() => _view.ClearSelection()) { text = "Clear", tooltip = "Select nothing (Esc)." };
      none.AddToClassList("ts-secondary");
      head.Add(none);
      body.Add(head);
      _assign = new VisualElement();
      _assign.AddToClassList("ts-chips");
      body.Add(_assign);

      var groupsTitle = new Label("Groups");
      groupsTitle.AddToClassList("ts-card__title");
      body.Add(groupsTitle);
      _groups = new VisualElement();
      body.Add(_groups);
      SetMode(PartsView.Mode.Parts);
      return body;
    }

    VisualElement KindsBody()
    {
      var body = new VisualElement();
      _kinds = new VisualElement();
      body.Add(_kinds);
      return body;
    }

    VisualElement LayersBody()
    {
      var body = new VisualElement();
      _layers = new VisualElement();
      body.Add(_layers);
      var add = new Button(AddLayer) { text = "Add layer" };
      add.AddToClassList("ts-add");
      body.Add(add);
      return body;
    }

    // Four repeats are a texture twice the size tiled here, since an Image never repeats its texture.
    void ShowPreview()
    {
      if (_preview == null || _previewPixels.Length == 0) return;
      bool four = SessionState.GetBool("ts-preview-repeat", false);
      int n = PreviewSize, size = four ? n * 2 : n;
      if (_previewTexture == null || _previewTexture.width != size)
      {
        if (_previewTexture != null) DestroyImmediate(_previewTexture);
        _previewTexture = new Texture2D(size, size, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
      }
      var pixels = _previewPixels;
      if (four)
      {
        pixels = new Color32[size * size];
        for (int y = 0; y < size; y++)
        {
          Array.Copy(_previewPixels, y % n * n, pixels, y * size, n);
          Array.Copy(_previewPixels, y % n * n, pixels, y * size + n, n);
        }
      }
      _previewTexture.SetPixels32(pixels);
      _previewTexture.Apply(false);
      _preview.image = _previewTexture;
    }

    VisualElement PreviewBody()
    {
      var body = new VisualElement();
      var row = new VisualElement();
      row.AddToClassList("ts-row");
      var repeat = new Toggle("Show four repeats") { value = SessionState.GetBool("ts-preview-repeat", false) };
      repeat.AddToClassList("ts-grow");
      repeat.RegisterValueChangedCallback(e =>
      {
        SessionState.SetBool("ts-preview-repeat", e.newValue);
        ShowPreview();
      });
      row.Add(repeat);
      _previewNote = new Label();
      _previewNote.AddToClassList("ts-count");
      row.Add(_previewNote);
      body.Add(row);
      _preview = new Image { scaleMode = ScaleMode.StretchToFill };
      _preview.AddToClassList("ts-preview-image");
      _preview.RegisterCallback<GeometryChangedEvent>(e =>
      {
        float w = e.newRect.width;
        if (w > 0f && Mathf.Abs(e.newRect.height - w) > 0.5f) _preview.style.height = w;
      });
      body.Add(_preview);
      return body;
    }

    VisualElement OutputBody()
    {
      var body = new VisualElement();
      body.Add(Field(serializedObject.FindProperty("Tile"), "Tile (m)"));
      var row = new VisualElement();
      row.AddToClassList("ts-row");
      var ppm = Field(serializedObject.FindProperty("PixelsPerMetre"), "Pixels per metre");
      ppm.AddToClassList("ts-grow");
      row.Add(ppm);
      _outputSize = new Label();
      _outputSize.AddToClassList("ts-count");
      row.Add(_outputSize);
      body.Add(row);
      body.Add(Field(serializedObject.FindProperty("HeightRangeCm"), "Height range (cm)"));
      body.Add(Field(serializedObject.FindProperty("Template"), "Settings from"));
      body.Add(Field(serializedObject.FindProperty("KeepInside"), "Keep parts inside the tile"));
      body.Add(Field(serializedObject.FindProperty("Seed"), "Seed"));
      var layer = Field(serializedObject.FindProperty("Layer"), "Terrain layer");
      layer.SetEnabled(false);
      body.Add(layer);
      return body;
    }

    VisualElement BakeBar()
    {
      var bar = new VisualElement();
      bar.AddToClassList("ts-bake");
      var row = new VisualElement();
      row.AddToClassList("ts-row");
      var bake = new Button(Bake) { text = "Bake" };
      bake.AddToClassList("ts-primary");
      bake.AddToClassList("ts-grow");
      row.Add(bake);
      var ground = new Button(() => Run("Exporting the ground", () => RescatterBake.ExportGround(Recipe))) { text = "Export ground" };
      ground.tooltip = "Write the ground with the kinds lifted out beside the recipe, as its own texture set.";
      ground.AddToClassList("ts-secondary");
      ground.AddToClassList("ts-tall");
      row.Add(ground);
      bar.Add(row);
      _result = new Label();
      _result.AddToClassList("ts-hint");
      bar.Add(_result);
      _previews = new VisualElement();
      _previews.AddToClassList("ts-previews");
      bar.Add(_previews);
      return bar;
    }

    // ---------------------------------------------------------------- pieces and groups

    void LoadSource()
    {
      if (_view == null) return;
      var albedo = Recipe.BaseAlbedo;
      if (albedo == null)
      {
        _map = null;
        UpdateStatus();
        return;
      }
      var image = RescatterImage.Read(albedo);
      // Shown lit by its normal map, as the preview is, so its relief reads; pieces are still found on the albedo.
      var normal = Recipe.BaseNormal != null ? RescatterImage.Read(Recipe.BaseNormal, image.Width, image.Height) : null;
      var mask = Recipe.BaseMask != null ? RescatterImage.Read(Recipe.BaseMask, image.Width, image.Height) : null;
      _source = RescatterBake.Shaded(image, normal, mask);
      _view.SetSource(_source, image.Width, image.Height);
      _map = Pieces.Cached(Recipe) ?? _map;
      // A recipe whose kinds already hold pieces (a sample, a recipe from another machine) finds them at once, so its
      // kinds show as sorted instead of waiting for Find pieces.
      if (_map == null && Recipe.Kinds.Exists(k => k.Pieces.Count > 0))
      {
        FindPieces();
        return;
      }
      Refresh();
    }

    void FindPieces()
    {
      if (Recipe.BaseAlbedo == null) return;
      try
      {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        _map = Pieces.Find(Recipe, progress: (what, t) => EditorUtility.DisplayProgressBar("Rescatter", what, t));
        _result.text = $"Cut {_map.Pieces.Length} pieces and grouped them in {watch.ElapsedMilliseconds / 1000f:0.0} s.";
      }
      catch (Exception e)
      {
        _result.text = e.Message;
        Debug.LogException(e);
      }
      finally
      {
        EditorUtility.ClearProgressBar();
      }
      ClearThumbs();
      Refresh();
    }

    void Refresh()
    {
      if (_view == null) return;
      if (_map != null)
      {
        _kindOf = Pieces.KindsOf(Recipe, _map);
        (_groupOf, _groupList) = _map.GroupsAt(Recipe.Spread);
      }
      else
      {
        _kindOf = Array.Empty<int>();
        _groupOf = Array.Empty<int>();
        _groupList = new List<List<int>>();
      }
      _kindSignature = KindSignature();
      _view.SetParts(_map, (int[])_kindOf.Clone(), Colours());
      RebuildAssign();
      RebuildGroups();
      RefreshKindCounts();
      UpdateStatus();
      OnHovered(-1);
      SchedulePreview();
    }

    void Regroup()
    {
      if (_map == null) return;
      (_groupOf, _groupList) = _map.GroupsAt(Recipe.Spread);
      RebuildGroups();
    }

    Color[] Colours()
    {
      var colours = new Color[Recipe.Kinds.Count];
      for (int k = 0; k < colours.Length; k++) colours[k] = Recipe.Kinds[k].Colour;
      return colours;
    }

    void RebuildGroups()
    {
      if (_groups == null) return;
      _groups.Clear();
      if (_map == null)
      {
        var none = new Label("Find the pieces to see their groups.");
        none.AddToClassList("ts-hint");
        _groups.Add(none);
        return;
      }
      int shown = 0, smallGroups = 0, smallPieces = 0;
      for (int g = 0; g < _groupList.Count; g++)
      {
        if (_groupList[g].Count < 3)
        {
          smallGroups++;
          smallPieces += _groupList[g].Count;
          continue;
        }
        if (shown >= ShownGroups)
        {
          smallGroups++;
          smallPieces += _groupList[g].Count;
          continue;
        }
        _groups.Add(GroupCard(g));
        shown++;
      }
      if (smallGroups > 0)
      {
        var rest = new Label($"And {smallPieces} pieces in {smallGroups} smaller groups. Select them in the view to put them into a kind.");
        rest.AddToClassList("ts-hint");
        _groups.Add(rest);
      }
    }

    VisualElement GroupCard(int group)
    {
      var members = _groupList[group];
      var card = new VisualElement();
      card.AddToClassList("ts-group");
      var thumbs = new VisualElement();
      thumbs.AddToClassList("ts-group__thumbs");
      for (int t = 0; t < Math.Min(GroupThumbs, members.Count); t++)
      {
        int piece = members[t * members.Count / Math.Min(GroupThumbs, members.Count)];
        var thumb = new VisualElement();
        thumb.AddToClassList("ts-thumb");
        thumb.AddToClassList("ts-thumb--small");
        thumb.style.backgroundImage = Thumb(piece);
        thumbs.Add(thumb);
      }
      card.Add(thumbs);
      var foot = new VisualElement();
      foot.AddToClassList("ts-row");
      var count = new Label($"{members.Count} pieces");
      count.AddToClassList("ts-group__count");
      foot.Add(count);
      var select = new Button(() => _view.SelectPieces(members, false)) { text = "Select", tooltip = "Select this group's pieces in the view." };
      select.AddToClassList("ts-secondary");
      foot.Add(select);
      var kind = new DropdownField { tooltip = "Put every piece of this group into a kind." };
      kind.AddToClassList("ts-kind-choice");
      var choices = new List<string> { NoKind };
      foreach (var k in Recipe.Kinds) choices.Add(k.Name);
      choices.Add(NewKind);
      int first = _kindOf.Length > 0 ? _kindOf[members[0]] : -1;
      bool mixed = false;
      foreach (int p in members)
        if (_kindOf[p] != first) mixed = true;
      string current = mixed ? "Mixed" : first >= 0 ? Recipe.Kinds[first].Name : NoKind;
      if (mixed) choices.Insert(0, current);
      kind.choices = choices;
      kind.SetValueWithoutNotify(current);
      kind.RegisterValueChangedCallback(e =>
      {
        if (e.newValue == "Mixed") return;
        AssignPieces(members, e.newValue == NoKind ? -1 : e.newValue == NewKind ? AddKind() : Recipe.Kinds.FindIndex(k => k.Name == e.newValue));
      });
      foot.Add(kind);
      card.Add(foot);
      if (!mixed && first >= 0) card.style.borderLeftColor = Recipe.Kinds[first].Colour;
      card.EnableInClassList("ts-group--kind", !mixed && first >= 0);
      card.RegisterCallback<PointerEnterEvent>(_ => _view.Light(members));
      card.RegisterCallback<PointerLeaveEvent>(_ => _view.Light(null));
      return card;
    }

    void RebuildAssign()
    {
      if (_assign == null) return;
      _assign.Clear();
      for (int k = 0; k < Recipe.Kinds.Count; k++)
        _assign.Add(AssignChip(k, Recipe.Kinds[k].Name, Recipe.Kinds[k].Colour, k < 9 ? $"{k + 1}" : ""));
      _assign.Add(AssignChip(-1, NoKind, null, "0"));
      _assign.Add(AssignChip(-2, NewKind, null, "N"));
      OnSelectionChanged();
    }

    VisualElement AssignChip(int target, string text, Color? colour, string key)
    {
      string what = target >= 0 ? $"Put the selected pieces into {text}" : target == -1 ? "Take the selected pieces out of their kinds" :
        "Make a new kind of the selected pieces";
      var chip = new VisualElement { tooltip = what + (key.Length > 0 ? $". Key: {key}." : "."), userData = target };
      chip.AddToClassList("ts-chip");
      var dot = new VisualElement();
      dot.AddToClassList("ts-chip__dot");
      if (colour.HasValue) dot.style.backgroundColor = colour.Value;
      else dot.AddToClassList(target == -1 ? "ts-chip__dot--none" : "ts-chip__dot--new");
      chip.Add(dot);
      chip.Add(new Label(text));
      if (key.Length > 0)
      {
        var hint = new Label(key);
        hint.AddToClassList("ts-chip__key");
        chip.Add(hint);
      }
      chip.RegisterCallback<ClickEvent>(_ => AssignSelected(target));
      return chip;
    }

    void OnSelectionChanged()
    {
      if (_selection == null || _view == null) return;
      int n = _view.Selected.Count;
      _selection.text = n == 0 ? "Select pieces in the view to sort them." : $"Put {n} selected {(n == 1 ? "piece" : "pieces")} into:";
      foreach (var chip in _assign.Children()) chip.EnableInClassList("ts-chip--idle", n == 0);
    }

    void OnKey(KeyDownEvent e)
    {
      if (e.actionKey && e.keyCode == KeyCode.A) _view.SelectAllShown();
      else if (e.keyCode == KeyCode.Escape) _view.ClearSelection();
      else if (e.keyCode is >= KeyCode.Alpha1 and <= KeyCode.Alpha9 && e.keyCode - KeyCode.Alpha1 < Recipe.Kinds.Count)
        AssignSelected(e.keyCode - KeyCode.Alpha1);
      else if (e.keyCode is >= KeyCode.Keypad1 and <= KeyCode.Keypad9 && e.keyCode - KeyCode.Keypad1 < Recipe.Kinds.Count)
        AssignSelected(e.keyCode - KeyCode.Keypad1);
      else if (e.keyCode is KeyCode.Alpha0 or KeyCode.Keypad0) AssignSelected(-1);
      else if (e.keyCode == KeyCode.N) AssignSelected(-2);
      else return;
      e.StopPropagation();
    }

    void AssignSelected(int target)
    {
      if (_view == null || _view.Selected.Count == 0) return;
      AssignPieces(new List<int>(_view.Selected), target == -2 ? AddKind() : target);
    }

    void AssignPieces(List<int> pieces, int kind)
    {
      if (_map == null || pieces.Count == 0) return;
      Undo.RecordObject(Recipe, "Sort pieces");
      Pieces.Assign(Recipe, _map, pieces, kind);
      EditorUtility.SetDirty(Recipe);
      serializedObject.Update();
      foreach (int p in pieces) _kindOf[p] = kind;
      _kindSignature = KindSignature();
      _view.SetParts(_map, (int[])_kindOf.Clone(), Colours());
      RebuildGroups();
      RebuildKinds();
      UpdateStatus();
      SchedulePreview();
    }

    int AddKind()
    {
      Undo.RecordObject(Recipe, "Add kind");
      int n = Recipe.Kinds.Count;
      string name;
      for (int k = n + 1; ; k++)
      {
        name = $"Kind {k}";
        if (!Recipe.Kinds.Exists(x => x.Name == name)) break;
      }
      Recipe.Kinds.Add(new RescatterRecipe.Kind { Name = name, Colour = Palette[n % Palette.Length] });
      EditorUtility.SetDirty(Recipe);
      serializedObject.Update();
      RebuildKinds();
      RebuildAssign();
      RefreshSourceChoices();
      return n;
    }

    void OnHovered(int piece)
    {
      if (_hover == null) return;
      if (_map == null || piece < 0 || piece >= _map.Pieces.Length)
      {
        _hover.text = _map == null
          ? "Find the pieces to see them here."
          : "Click a piece to select it, Ctrl+click to toggle one, Shift+click to add one, drag to select an area. Scroll to " +
            "zoom, drag with the right mouse button to pan. Point at a group below to light its pieces.";
        return;
      }
      var p = _map.Pieces[piece];
      int k = _kindOf[piece];
      int g = _groupOf.Length > piece ? _groupOf[piece] : -1;
      string group = g >= 0 && g < _groupList.Count ? $"a group of {_groupList[g].Count}" : "no group";
      _hover.text = $"A piece of {p.Pixels} pixels in {group}: {(k >= 0 ? Recipe.Kinds[k].Name : "in no kind, it stays in the ground")}.";
    }

    void SetMode(PartsView.Mode mode)
    {
      if (mode == PartsView.Mode.Ground)
      {
        if (_map == null || Recipe.BaseAlbedo == null) return;
        RescatterBake.Prepared? prepared = null;
        Run("Lifting the kinds out", () =>
        {
          prepared = RescatterBake.Prepare(Recipe);
          return "";
        });
        if (prepared == null) return;
        _view.SetGround(prepared.Ground);
      }
      _view.Show(mode);
      foreach (var button in _modes.Children()) button.EnableInClassList("ts-seg--on", button.name == mode.ToString());
    }

    Texture2D Thumb(int piece)
    {
      if (_thumbs.TryGetValue(piece, out var cached) && cached != null) return cached;
      var map = _map!;
      var b = map.Pieces[piece].Bounds;
      var texture = new Texture2D(ThumbSize, ThumbSize, TextureFormat.RGBA32, false) { hideFlags = HideFlags.HideAndDontSave };
      var pixels = new Color32[ThumbSize * ThumbSize];
      float span = Mathf.Max(b.width, b.height) + 4f;
      float ox = b.center.x - span * 0.5f, oy = b.center.y - span * 0.5f;
      for (int y = 0; y < ThumbSize; y++)
      for (int x = 0; x < ThumbSize; x++)
      {
        int sx = PieceMap.Wrap(Mathf.FloorToInt(ox + (x + 0.5f) / ThumbSize * span), map.Width);
        int sy = PieceMap.Wrap(Mathf.FloorToInt(oy + (y + 0.5f) / ThumbSize * span), map.Height);
        int i = sy * map.Width + sx;
        var c = i < _source.Length ? _source[i] : new Color32(128, 128, 128, 255);
        c.a = (byte)(map.Label[i] == piece + 1 ? 255 : 0);
        pixels[y * ThumbSize + x] = c;
      }
      texture.SetPixels32(pixels);
      texture.Apply(false);
      _thumbs[piece] = texture;
      return texture;
    }

    void ClearThumbs()
    {
      foreach (var t in _thumbs.Values)
        if (t != null) DestroyImmediate(t);
      _thumbs.Clear();
    }

    void UpdateStatus()
    {
      if (_status == null) return;
      bool stale = _map != null && _map.Hash != Pieces.HashOf(Recipe);
      _stale.style.display = stale ? DisplayStyle.Flex : DisplayStyle.None;
      _status.RemoveFromClassList("ts-pill--ok");
      _status.RemoveFromClassList("ts-pill--warn");
      if (Recipe.BaseAlbedo == null)
      {
        _status.text = "No source";
        _status.AddToClassList("ts-pill--warn");
      }
      else if (_map == null)
      {
        _status.text = "Not split yet";
        _status.AddToClassList("ts-pill--warn");
      }
      else if (stale)
      {
        _status.text = "Find the pieces again";
        _status.AddToClassList("ts-pill--warn");
      }
      else
      {
        int lifted = 0;
        foreach (int k in _kindOf)
          if (k >= 0) lifted++;
        _status.text = $"{lifted} of {_map.Pieces.Length} pieces lifted";
        _status.AddToClassList("ts-pill--ok");
      }
    }

    // ---------------------------------------------------------------- kinds

    string KindSignature()
    {
      var text = new System.Text.StringBuilder();
      foreach (var k in Recipe.Kinds) text.Append(k.Name).Append(k.Colour).Append(k.JoinCm).Append(k.Pieces.Count).Append('|');
      return text.ToString();
    }

    void OnKindsEdited()
    {
      string signature = KindSignature();
      if (signature == _kindSignature) return;
      bool countChanged = _kinds.childCount != Recipe.Kinds.Count;
      _kindSignature = signature;
      if (countChanged) RebuildKinds();
      if (_map != null)
      {
        _kindOf = Pieces.KindsOf(Recipe, _map);
        _view.SetParts(_map, (int[])_kindOf.Clone(), Colours());
      }
      RebuildAssign();
      RebuildGroups();
      RefreshKindCounts();
      RefreshSourceChoices();
      UpdateStatus();
      SchedulePreview();
    }

    void RebuildKinds()
    {
      if (_kinds == null) return;
      _kinds.Clear();
      var kinds = serializedObject.FindProperty("Kinds");
      for (int k = 0; k < kinds.arraySize; k++) _kinds.Add(KindCard(kinds.GetArrayElementAtIndex(k), k));
      if (kinds.arraySize == 0)
      {
        var none = new Label("No kinds yet. Put a group or selected pieces into a new kind above.");
        none.AddToClassList("ts-hint");
        _kinds.Add(none);
      }
      _kinds.Bind(serializedObject);
      RefreshKindCounts();
    }

    VisualElement KindCard(SerializedProperty kind, int index)
    {
      var card = new VisualElement();
      card.AddToClassList("ts-card");
      var head = new VisualElement();
      head.AddToClassList("ts-card__head");
      var colour = new ColorField { showAlpha = false };
      colour.AddToClassList("ts-swatch");
      colour.BindProperty(kind.FindPropertyRelative("Colour"));
      head.Add(colour);
      var name = new TextField();
      name.AddToClassList("ts-grow");
      name.BindProperty(kind.FindPropertyRelative("Name"));
      name.RegisterValueChangedCallback(e => Rename(e.previousValue, e.newValue));
      head.Add(name);
      var count = new Label { name = "count" };
      count.AddToClassList("ts-count");
      head.Add(count);
      var export = new Button(() => Run("Exporting parts", () => RescatterBake.ExportParts(Recipe, index))) { text = "Export" };
      export.tooltip = "Write this kind's parts beside the recipe as textures (colour with alpha, and height).";
      export.AddToClassList("ts-secondary");
      head.Add(export);
      head.Add(IconButton("TreeEditor.Trash", "Remove the kind. Its pieces stay in the ground.", () => RemoveKind(index)));
      card.Add(head);
      card.Add(Field(kind.FindPropertyRelative("JoinCm"), "Join within (cm)"));
      var parts = new Foldout { text = "Pieces", value = false, viewDataKey = $"ts-kind-pieces-{index}" };
      parts.AddToClassList("ts-parts");
      var scroll = new ScrollView(ScrollViewMode.Vertical);
      var grid = new VisualElement();
      grid.AddToClassList("ts-thumbs");
      scroll.Add(grid);
      parts.Add(scroll);
      parts.RegisterValueChangedCallback(e =>
      {
        if (e.target == parts && e.newValue) FillKindThumbs(index, grid, scroll);
      });
      parts.RegisterCallback<GeometryChangedEvent>(_ =>
      {
        if (parts.value && grid.childCount == 0 && _map != null) FillKindThumbs(index, grid, scroll);
      });
      card.Add(parts);
      return card;
    }

    void FillKindThumbs(int kind, VisualElement grid, ScrollView scroll)
    {
      grid.Clear();
      if (_map == null) return;
      int shown = 0, total = 0;
      for (int p = 0; p < _kindOf.Length; p++)
      {
        if (_kindOf[p] != kind) continue;
        total++;
        if (shown >= KindThumbs) continue;
        shown++;
        int piece = p;
        var thumb = new VisualElement { tooltip = "Click to find and select it (Ctrl or Shift adds it), right-click to move it." };
        thumb.AddToClassList("ts-thumb");
        thumb.style.backgroundImage = Thumb(p);
        thumb.RegisterCallback<ClickEvent>(e => _view.Focus(piece, e.actionKey || e.shiftKey));
        thumb.AddManipulator(new ContextualMenuManipulator(e =>
        {
          for (int k = 0; k < Recipe.Kinds.Count; k++)
          {
            int target = k;
            e.menu.AppendAction($"Move to/{Recipe.Kinds[k].Name}", _ => AssignPieces(new List<int> { piece }, target),
              k == kind ? DropdownMenuAction.Status.Checked : DropdownMenuAction.Status.Normal);
          }
          e.menu.AppendAction("Leave in the ground", _ => AssignPieces(new List<int> { piece }, -1));
        }));
        grid.Add(thumb);
      }
      if (total > shown)
      {
        var more = new Label($"and {total - shown} more");
        more.AddToClassList("ts-hint");
        grid.Add(more);
      }
      float width = scroll.resolvedStyle.width;
      int perRow = Mathf.Max(1, Mathf.FloorToInt((float.IsNaN(width) || width <= 0f ? 380f : width - 14f) / 47f));
      int rows = Mathf.CeilToInt(shown / (float)perRow) + (total > shown ? 1 : 0);
      scroll.style.height = Mathf.Min(260f, Mathf.Max(1, rows) * 47f + 4f);
    }

    void RefreshKindCounts()
    {
      if (_kinds == null) return;
      var counts = new int[Recipe.Kinds.Count];
      foreach (int k in _kindOf)
        if (k >= 0 && k < counts.Length) counts[k]++;
      for (int k = 0; k < counts.Length && k < _kinds.childCount; k++)
        if (_kinds[k].Q<Label>("count") is { } label) label.text = _map == null ? "" : $"{counts[k]} pieces";
    }

    void Rename(string from, string to)
    {
      if (string.IsNullOrEmpty(from) || from == to) return;
      var layers = serializedObject.FindProperty("Layers");
      for (int i = 0; i < layers.arraySize; i++)
      {
        var source = layers.GetArrayElementAtIndex(i).FindPropertyRelative("Source");
        if (source.stringValue == from) source.stringValue = to;
      }
      serializedObject.ApplyModifiedProperties();
      RebuildAssign();
      RefreshSourceChoices();
    }

    void RemoveKind(int index)
    {
      Undo.RecordObject(Recipe, "Remove kind");
      Recipe.Kinds.RemoveAt(index);
      EditorUtility.SetDirty(Recipe);
      serializedObject.Update();
      RebuildKinds();
      Refresh();
    }

    // ---------------------------------------------------------------- layers

    void RebuildLayers()
    {
      if (_layers == null) return;
      _layers.Clear();
      _sourceFields.Clear();
      var layers = serializedObject.FindProperty("Layers");
      for (int i = 0; i < layers.arraySize; i++) _layers.Add(LayerCard(layers.GetArrayElementAtIndex(i), i));
      _layers.Bind(serializedObject);
      UpdateLayerHints();
      SchedulePreview();
    }

    VisualElement LayerCard(SerializedProperty layer, int index)
    {
      var card = new VisualElement();
      card.AddToClassList("ts-card");
      var head = new VisualElement();
      head.AddToClassList("ts-card__head");
      var enabled = new Toggle { tooltip = "Lay this layer." };
      enabled.BindProperty(layer.FindPropertyRelative("Enabled"));
      enabled.RegisterValueChangedCallback(e => card.EnableInClassList("ts-card--off", !e.newValue));
      head.Add(enabled);
      var name = new TextField();
      name.AddToClassList("ts-grow");
      name.BindProperty(layer.FindPropertyRelative("Name"));
      head.Add(name);
      var sourceProperty = layer.FindPropertyRelative("Source");
      var source = new DropdownField { tooltip = sourceProperty.tooltip, userData = index };
      source.AddToClassList("ts-source");
      _sourceFields.Add(source);
      head.Add(source);
      head.Add(IconButton("TreeEditor.Trash", "Remove the layer.", () => RemoveLayer(index)));
      card.Add(head);

      var own = new VisualElement();
      own.Add(Field(layer.FindPropertyRelative("Sprites"), "Textures"));
      own.Add(Field(layer.FindPropertyRelative("SplitIslands"), "Split into islands"));
      own.Add(Field(layer.FindPropertyRelative("SizeCm"), "Size (cm)"));
      card.Add(own);
      var parts = new VisualElement();
      parts.Add(Field(layer.FindPropertyRelative("Scale"), "Scale"));
      card.Add(parts);

      var density = new VisualElement();
      density.AddToClassList("ts-row");
      var perSquareMetre = Field(layer.FindPropertyRelative("PerSquareMetre"), "Per square metre");
      perSquareMetre.AddToClassList("ts-grow");
      density.Add(perSquareMetre);
      var perTile = new Label { name = "per-tile" };
      perTile.AddToClassList("ts-count");
      density.Add(perTile);
      card.Add(density);
      card.TrackPropertyValue(layer.FindPropertyRelative("PerSquareMetre"), _ => UpdateLayerHints());

      foreach (var (field, label) in new[]
               {
                 ("Rotation", "Rotation"), ("SpacingCm", "Spacing (cm)"), ("Clustering", "Clustering"),
                 ("ClusterSizeCm", "Cluster size (cm)"), ("HeightCm", "Height (cm)"), ("Brightness", "Brightness"),
                 ("ContactShadow", "Contact shadow"),
               })
        card.Add(Field(layer.FindPropertyRelative(field), label));

      void ShowFor(string value)
      {
        bool isOwn = string.IsNullOrEmpty(value);
        own.style.display = isOwn ? DisplayStyle.Flex : DisplayStyle.None;
        parts.style.display = isOwn ? DisplayStyle.None : DisplayStyle.Flex;
      }
      source.RegisterValueChangedCallback(e =>
      {
        string value = e.newValue == OwnTextures ? "" : StripMissing(e.newValue);
        var property = serializedObject.FindProperty("Layers").GetArrayElementAtIndex(index).FindPropertyRelative("Source");
        if (property.stringValue != value)
        {
          property.stringValue = value;
          serializedObject.ApplyModifiedProperties();
        }
        ShowFor(value);
      });
      ShowFor(sourceProperty.stringValue);
      card.EnableInClassList("ts-card--off", !layer.FindPropertyRelative("Enabled").boolValue);
      FillSource(source, sourceProperty.stringValue);
      return card;
    }

    void RefreshSourceChoices()
    {
      var layers = serializedObject.FindProperty("Layers");
      foreach (var field in _sourceFields)
      {
        int index = (int)field.userData;
        if (index < layers.arraySize) FillSource(field, layers.GetArrayElementAtIndex(index).FindPropertyRelative("Source").stringValue);
      }
    }

    void FillSource(DropdownField field, string value)
    {
      var choices = new List<string>();
      foreach (var k in Recipe.Kinds) choices.Add(k.Name);
      choices.Add(OwnTextures);
      string shown = string.IsNullOrEmpty(value) ? OwnTextures : value;
      bool missing = !string.IsNullOrEmpty(value) && !Recipe.Kinds.Exists(k => k.Name == value);
      if (missing)
      {
        shown = value + " (missing)";
        choices.Insert(0, shown);
      }
      field.choices = choices;
      field.SetValueWithoutNotify(shown);
      field.EnableInClassList("ts-source--missing", missing);
    }

    static string StripMissing(string value) => value.EndsWith(" (missing)") ? value[..^" (missing)".Length] : value;

    void UpdateLayerHints()
    {
      if (_layers == null) return;
      float area = Recipe.Tile * Recipe.Tile;
      for (int i = 0; i < _layers.childCount && i < Recipe.Layers.Count; i++)
      {
        var label = _layers[i].Q<Label>("per-tile");
        if (label == null) continue;
        float count = Recipe.Layers[i].PerSquareMetre * area;
        label.text = count < 10f ? $"about {count:0.#} per tile" : $"about {Mathf.RoundToInt(count)} per tile";
      }
    }

    void AddLayer()
    {
      Undo.RecordObject(Recipe, "Add layer");
      var unused = Recipe.Kinds.Find(k => !Recipe.Layers.Exists(l => l.Source == k.Name));
      Recipe.Layers.Add(new RescatterRecipe.DecalLayer
      {
        Name = unused?.Name ?? $"Layer {Recipe.Layers.Count + 1}",
        Source = unused?.Name ?? "",
      });
      EditorUtility.SetDirty(Recipe);
      serializedObject.Update();
    }

    void RemoveLayer(int index)
    {
      Undo.RecordObject(Recipe, "Remove layer");
      Recipe.Layers.RemoveAt(index);
      EditorUtility.SetDirty(Recipe);
      serializedObject.Update();
    }

    // ---------------------------------------------------------------- preview, output, bake

    void SchedulePreview()
    {
      if (_preview == null) return;
      _previewNote.text = "updating";
      _previewJob?.Pause();
      _previewJob = _preview.schedule.Execute(UpdatePreview).StartingIn(200);
    }

    void UpdatePreview()
    {
      if (Recipe.BaseAlbedo == null)
      {
        _previewNote.text = "";
        return;
      }
      try
      {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        bool preparing = RescatterBake.PreparedOf(Recipe) == null;
        if (preparing) EditorUtility.DisplayProgressBar("Rescatter", "Lifting the kinds out", 0.5f);
        _previewPixels = RescatterBake.Preview(Recipe, PreviewSize);
        ShowPreview();
        _previewNote.text = $"{watch.ElapsedMilliseconds} ms";
      }
      catch (Exception e)
      {
        _previewNote.text = e.Message;
        Debug.LogException(e);
      }
      finally
      {
        EditorUtility.ClearProgressBar();
      }
    }

    void UpdateOutputSize()
    {
      if (_outputSize == null) return;
      int size = Mathf.Clamp(Mathf.RoundToInt(Recipe.Tile * Recipe.PixelsPerMetre), 64, 4096);
      _outputSize.text = $"{size} px";
    }

    void Bake()
    {
      Run("Baking", () => RescatterBake.Run(Recipe));
      ShowBaked();
    }

    void Run(string what, Func<string> work)
    {
      try
      {
        EditorUtility.DisplayProgressBar("Rescatter", what, 0.5f);
        string result = work();
        if (result.Length > 0)
        {
          _result.text = result;
          Debug.Log($"[Rescatter] {Recipe.name}: {result}");
        }
      }
      catch (Exception e)
      {
        _result.text = e.Message;
        Debug.LogException(e);
      }
      finally
      {
        EditorUtility.ClearProgressBar();
      }
    }

    void ShowBaked()
    {
      _previews.Clear();
      var layer = Recipe.Layer;
      if (layer == null) return;
      foreach (var (texture, label) in new (Texture2D?, string)[]
               { (layer.diffuseTexture, "Albedo"), (layer.normalMapTexture, "Normal"), (layer.maskMapTexture, "Mask") })
      {
        if (texture == null) continue;
        var column = new VisualElement();
        column.AddToClassList("ts-preview");
        var image = new Image { image = texture, scaleMode = ScaleMode.StretchToFill };
        image.AddToClassList("ts-preview__image");
        image.RegisterCallback<GeometryChangedEvent>(e =>
        {
          float w = e.newRect.width;
          if (w > 0f && Mathf.Abs(e.newRect.height - w) > 0.5f) image.style.height = w;
        });
        column.Add(image);
        var caption = new Label(label);
        caption.AddToClassList("ts-hint");
        column.Add(caption);
        _previews.Add(column);
      }
    }
  }
}
