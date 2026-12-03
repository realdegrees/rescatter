#nullable enable
using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Rescatter
{
  /// <summary>
  /// The source with its pieces marked in their kinds' colours. A click selects a piece (Ctrl toggles, Shift adds), a left
  /// drag draws a selection rectangle, scroll zooms around the pointer and a right or middle drag pans. Pieces of one
  /// group can be lit together.
  /// </summary>
  sealed class PartsView : VisualElement
  {
    public enum Mode { Parts, Source, Ground }

    const float DragThreshold = 4f;
    static readonly Color SelectedFill = new(1f, 1f, 1f);
    static readonly Color SelectedEdge = new(0.2f, 0.9f, 1f);

    readonly Image _image = new();
    readonly Label _empty = new();
    readonly VisualElement _marquee = new();
    readonly HashSet<int> _selected = new();
    Texture2D? _texture;
    Color32[] _source = Array.Empty<Color32>();
    Color32[] _ground = Array.Empty<Color32>();
    Color32[] _pixels = Array.Empty<Color32>();
    PieceMap? _map;
    int[] _group = Array.Empty<int>();
    Color[] _colours = Array.Empty<Color>();
    int _width, _height;
    Rect _uv = new(0f, 0f, 1f, 1f);
    readonly HashSet<int> _lit = new();
    int _hover = -1;
    bool _pressing, _marking, _panning;
    Vector2 _pressAt, _panFrom;
    EventModifiers _pressModifiers;

    public Mode Showing { get; private set; } = Mode.Parts;
    public IReadOnlyCollection<int> Selected => _selected;

    /// <summary>The part under the pointer changed (-1: none).</summary>
    public event Action<int>? Hovered;
    public event Action? SelectionChanged;

    public PartsView()
    {
      AddToClassList("lr-view");
      focusable = true;
      _image.AddToClassList("lr-view__image");
      _image.scaleMode = ScaleMode.StretchToFill;
      _image.pickingMode = PickingMode.Ignore;
      Add(_image);
      _empty.AddToClassList("lr-view__empty");
      _empty.text = "Pick a source albedo to see its parts.";
      Add(_empty);
      _marquee.AddToClassList("lr-view__marquee");
      _marquee.pickingMode = PickingMode.Ignore;
      _marquee.style.display = DisplayStyle.None;
      Add(_marquee);
      RegisterCallback<GeometryChangedEvent>(_ => KeepAspect());
      RegisterCallback<WheelEvent>(OnWheel);
      RegisterCallback<PointerDownEvent>(OnDown);
      RegisterCallback<PointerMoveEvent>(OnMove);
      RegisterCallback<PointerUpEvent>(OnUp);
      RegisterCallback<PointerLeaveEvent>(_ =>
      {
        if (!_pressing) SetHover(-1);
      });
      RegisterCallback<DetachFromPanelEvent>(_ => Release());
      RegisterCallback<AttachToPanelEvent>(_ =>
      {
        if (_texture != null || _source.Length == 0) return;
        CreateTexture();
        Redraw();
      });
    }

    public void SetSource(Color32[] pixels, int width, int height)
    {
      _source = pixels;
      _width = width;
      _height = height;
      _ground = Array.Empty<Color32>();
      if (_texture == null || _texture.width != width || _texture.height != height)
      {
        Release();
        CreateTexture();
      }
      _pixels = new Color32[pixels.Length];
      _empty.style.display = DisplayStyle.None;
      KeepAspect();
      Redraw();
    }

    public void SetGround(Color32[] pixels)
    {
      _ground = pixels;
      if (Showing == Mode.Ground) Redraw();
    }

    public void SetParts(PieceMap? map, int[] group, Color[] colours)
    {
      var previous = _map;
      _map = map != null && map.Width == _width && map.Height == _height ? map : null;
      _group = group;
      _colours = colours;
      if (_map != previous)
      {
        _selected.Clear();
        _hover = -1;
        SelectionChanged?.Invoke();
      }
      Redraw();
    }

    /// <summary>Sets the groups of some parts after they were sorted, and redraws just those.</summary>
    public void SetPartGroups(IEnumerable<int> parts, int[] group)
    {
      _group = group;
      foreach (int part in parts) Paint(part);
      Upload();
    }

    public bool Shown(int part) => _map != null && part >= 0 && part < _map.Pieces.Length;

    /// <summary>Lights a set of pieces (a group being pointed at), or none.</summary>
    public void Light(IEnumerable<int>? pieces)
    {
      var changed = new HashSet<int>(_lit);
      _lit.Clear();
      if (pieces != null) _lit.UnionWith(pieces);
      changed.UnionWith(_lit);
      foreach (int p in changed) Paint(p);
      Upload();
    }

    /// <summary>Selects a set of pieces (Ctrl or Shift: adds them).</summary>
    public void SelectPieces(IReadOnlyCollection<int> pieces, bool add) => Select(pieces, add ? Combine.Add : Combine.Replace);

    public void Show(Mode mode)
    {
      Showing = mode;
      Redraw();
    }

    public void ResetZoom()
    {
      _uv = new Rect(0f, 0f, 1f, 1f);
      _image.uv = _uv;
    }

    /// <summary>Zooms onto a part and selects it (Ctrl or Shift: adds it).</summary>
    public void Focus(int part, bool add = false)
    {
      if (_map == null || part < 0 || part >= _map.Pieces.Length) return;
      var b = _map.Pieces[part].Bounds;
      float span = Mathf.Clamp(Mathf.Max(b.width / (float)_width, b.height / (float)_height) * 4f, 0.04f, 1f);
      var centre = new Vector2(b.center.x / _width, b.center.y / _height);
      _uv = Clamp(new Rect(centre.x - span * 0.5f, centre.y - span * 0.5f, span, span));
      _image.uv = _uv;
      Select(new[] { part }, add ? Combine.Add : Combine.Replace);
    }

    public void SelectAllShown()
    {
      if (_map == null) return;
      var all = new List<int>();
      for (int p = 0; p < _map.Pieces.Length; p++)
        if (Shown(p)) all.Add(p);
      Select(all, Combine.Replace);
    }

    public void ClearSelection() => Select(Array.Empty<int>(), Combine.Replace);

    enum Combine { Replace, Add, Toggle }

    void Select(IReadOnlyCollection<int> parts, Combine how)
    {
      var changed = new HashSet<int>();
      if (how == Combine.Replace)
      {
        changed.UnionWith(_selected);
        _selected.Clear();
      }
      foreach (int p in parts)
      {
        if (!Shown(p)) continue;
        if (how == Combine.Toggle && _selected.Contains(p)) _selected.Remove(p);
        else _selected.Add(p);
        changed.Add(p);
      }
      foreach (int p in changed) Paint(p);
      Upload();
      SelectionChanged?.Invoke();
    }

    void CreateTexture()
    {
      _texture = new Texture2D(_width, _height, TextureFormat.RGBA32, false)
      {
        hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp,
      };
      _image.image = _texture;
    }

    void KeepAspect()
    {
      if (_width == 0) return;
      float w = resolvedStyle.width;
      if (float.IsNaN(w) || w <= 0f) return;
      float h = Mathf.Round(w * _height / _width);
      if (Mathf.Abs(resolvedStyle.height - h) > 0.5f) style.height = h;
    }

    void Redraw()
    {
      if (_texture == null) return;
      var basis = Showing == Mode.Ground && _ground.Length == _source.Length ? _ground : _source;
      Array.Copy(basis, _pixels, basis.Length);
      if (Showing == Mode.Parts && _map != null)
        for (int p = 0; p < _map.Pieces.Length; p++) Tint(p);
      Upload();
    }

    void Paint(int part)
    {
      if (_texture == null || _map == null || Showing != Mode.Parts || part < 0 || part >= _map.Pieces.Length) return;
      foreach (int i in _map.PixelsOf(part)) _pixels[i] = _source[i];
      Tint(part);
    }

    void Upload()
    {
      if (_texture == null) return;
      _texture.SetPixels32(_pixels);
      _texture.Apply(false);
    }

    // A piece in its kind's colour, edged, and a selected one white with a bright edge. A piece in no kind shows only while
    // it is pointed at or lit.
    void Tint(int part)
    {
      if (!Shown(part)) return;
      var map = _map!;
      int g = part < _group.Length ? _group[part] : -1;
      bool selected = _selected.Contains(part), lit = part == _hover || _lit.Contains(part);
      Color colour, edgeColour;
      float fill, edge;
      if (selected)
      {
        colour = SelectedFill;
        edgeColour = SelectedEdge;
        fill = lit ? 0.7f : 0.55f;
        edge = 1f;
      }
      else
      {
        colour = g >= 0 && g < _colours.Length ? _colours[g] : Color.white;
        edgeColour = colour;
        if (g < 0 && !lit) return;
        fill = g >= 0 ? (lit ? 0.75f : 0.5f) : 0.45f;
        edge = g >= 0 ? 1f : 0.9f;
      }
      int id = part + 1, w = _width, h = _height;
      foreach (int i in map.PixelsOf(part))
      {
        int x = i % w, y = i / w;
        bool border = map.Label[y * w + (x + 1) % w] != id || map.Label[y * w + (x - 1 + w) % w] != id ||
                      map.Label[(y + 1) % h * w + x] != id || map.Label[(y - 1 + h) % h * w + x] != id;
        Color basis = _source[i];
        _pixels[i] = border ? Color.Lerp(basis, edgeColour, edge) : Color.Lerp(basis, colour, fill);
      }
    }

    void SetHover(int part)
    {
      if (part == _hover) return;
      int old = _hover;
      _hover = part;
      Paint(old);
      Paint(part);
      Upload();
      Hovered?.Invoke(part);
    }

    Vector2 UvAt(Vector2 local) => new(
      _uv.x + local.x / Mathf.Max(1f, resolvedStyle.width) * _uv.width,
      _uv.y + (1f - local.y / Mathf.Max(1f, resolvedStyle.height)) * _uv.height);

    Vector2Int PixelAt(Vector2 local)
    {
      var uv = UvAt(local);
      return new Vector2Int(Mathf.Clamp((int)(uv.x * _width), 0, _width - 1), Mathf.Clamp((int)(uv.y * _height), 0, _height - 1));
    }

    int ShownPartAt(Vector2 local)
    {
      if (_map == null || Showing != Mode.Parts) return -1;
      var at = PixelAt(local);
      int part = _map.PieceAt(at.x, at.y);
      return Shown(part) ? part : -1;
    }

    void OnWheel(WheelEvent e)
    {
      if (_texture == null) return;
      float factor = e.delta.y > 0f ? 1.2f : 1f / 1.2f;
      var pivot = UvAt(e.localMousePosition);
      float size = Mathf.Clamp(_uv.width * factor, 0.02f, 1f);
      float k = size / _uv.width;
      _uv = Clamp(new Rect(pivot.x - (pivot.x - _uv.x) * k, pivot.y - (pivot.y - _uv.y) * k, size, size * _uv.height / _uv.width));
      _image.uv = _uv;
      e.StopPropagation();
    }

    void OnDown(PointerDownEvent e)
    {
      if (_texture == null) return;
      Focus();
      if (e.button == 1 || e.button == 2)
      {
        _panning = true;
        _panFrom = e.localPosition;
        this.CapturePointer(e.pointerId);
        e.StopPropagation();
        return;
      }
      if (e.button != 0 || _map == null || Showing != Mode.Parts) return;
      _pressing = true;
      _marking = false;
      _pressAt = e.localPosition;
      _pressModifiers = e.modifiers;
      this.CapturePointer(e.pointerId);
      e.StopPropagation();
    }

    void OnMove(PointerMoveEvent e)
    {
      if (_texture == null) return;
      if (_panning)
      {
        Vector2 delta = (Vector2)e.localPosition - _panFrom;
        _panFrom = e.localPosition;
        _uv.x -= delta.x / resolvedStyle.width * _uv.width;
        _uv.y += delta.y / resolvedStyle.height * _uv.height;
        _uv = Clamp(_uv);
        _image.uv = _uv;
        return;
      }
      if (_pressing && !_marking && Vector2.Distance(e.localPosition, _pressAt) > DragThreshold) _marking = true;
      if (_marking)
      {
        var r = Between(_pressAt, e.localPosition);
        _marquee.style.left = r.x;
        _marquee.style.top = r.y;
        _marquee.style.width = r.width;
        _marquee.style.height = r.height;
        _marquee.style.display = DisplayStyle.Flex;
        return;
      }
      SetHover(ShownPartAt(e.localPosition));
    }

    void OnUp(PointerUpEvent e)
    {
      if (this.HasPointerCapture(e.pointerId)) this.ReleasePointer(e.pointerId);
      if (_panning)
      {
        _panning = false;
        return;
      }
      if (!_pressing) return;
      _pressing = false;
      var how = (_pressModifiers & (EventModifiers.Control | EventModifiers.Command)) != 0 ? Combine.Toggle
        : (_pressModifiers & EventModifiers.Shift) != 0 ? Combine.Add : Combine.Replace;
      if (_marking)
      {
        _marking = false;
        _marquee.style.display = DisplayStyle.None;
        Select(PartsIn(Between(_pressAt, e.localPosition)), how == Combine.Toggle ? Combine.Add : how);
        return;
      }
      int part = ShownPartAt(e.localPosition);
      if (part < 0)
      {
        if (how == Combine.Replace) ClearSelection();
        return;
      }
      Select(new[] { part }, how);
    }

    // The shown parts whose centres lie inside a rectangle of the view.
    List<int> PartsIn(Rect local)
    {
      var result = new List<int>();
      if (_map == null) return result;
      var a = UvAt(new Vector2(local.xMin, local.yMax));
      var b = UvAt(new Vector2(local.xMax, local.yMin));
      var area = Rect.MinMaxRect(a.x * _width, a.y * _height, b.x * _width, b.y * _height);
      for (int p = 0; p < _map.Pieces.Length; p++)
      {
        if (!Shown(p)) continue;
        var c = _map.Pieces[p].Bounds.center;
        c.x = Mathf.Repeat(c.x, _width);
        c.y = Mathf.Repeat(c.y, _height);
        if (area.Contains(c)) result.Add(p);
      }
      return result;
    }

    static Rect Between(Vector2 a, Vector2 b) => Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));

    static Rect Clamp(Rect r)
    {
      r.width = Mathf.Min(r.width, 1f);
      r.height = Mathf.Min(r.height, 1f);
      r.x = Mathf.Clamp(r.x, 0f, 1f - r.width);
      r.y = Mathf.Clamp(r.y, 0f, 1f - r.height);
      return r;
    }

    void Release()
    {
      if (_texture != null) UnityEngine.Object.DestroyImmediate(_texture);
      _texture = null;
    }
  }
}
