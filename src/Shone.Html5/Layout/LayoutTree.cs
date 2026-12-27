using System.Globalization;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Text;
using AwAUI.Graphics.Text;

namespace Shone.Html5;

/// <summary>Cumulative counters for one document. CPU recording is not a GPU draw or a present.</summary>
public readonly record struct DocumentMetrics(long Styles, long Layouts, long Paragraphs, long GeometryFlushes,
    long Paints, long VisibleRows, long RectangleBatches, long Frames);

public sealed partial class LayoutTree
{
    private struct Box
    {
        public BoxStyle Style;
        public Rect Local;
        public FlowIndex? Flow;
        public int Owner, Slot, Ordinal;
        public float Available, AvailableHeight, DeferredExtent;
        public bool Measured, Dirty, Inline, Complex, AbsolutePath, Wrapped, FloatPath, IndefiniteHeightBasis;
        public byte GeneratedText;
        public GridConstraint GridConstraint;
    }

    private readonly DomTree _dom;
    private readonly TextEngine _text;
    private readonly PageCanvas _canvas;
    private readonly Dictionary<int, Bitmap> _images = [];
    private readonly Dictionary<int, ControlText> _controlText = [];
    private readonly HashSet<int> _style = [], _subtrees = [], _layout = [], _fixed = [];
    private CssCascade _css;
    private readonly Dictionary<int,CssCascade> _scopes = [];
    private readonly HashSet<int> _hostContexts = [], _changedCompositions = [];
    // Unlike moved subtrees, selector invalidations normally end at the
    // current tree scope. A shadow root marker starts inside its host.
    private readonly HashSet<int> _selectorSubtrees = [];
    private readonly Dictionary<int, string?> _contextChanges = [];
    private bool _usesFilters;
    private bool _hasNestedWheelPort;
    public bool UsesBackdrop { get; private set; }
    // Node numbers belong to the shared DOM arena. A small secondary document
    // may start at a large index. Allocate only pages actually used by it.
    private struct BoxStore
    {
        private const int Shift = 5, Size = 1 << Shift;
        private Box[]? _dense;
        private Box[]?[]? _pages;
        public int Length { get; private set; }

        public BoxStore(int length, bool sparse)
        {
            Length = length;
            if (sparse) _pages = new Box[(length + Size - 1) >> Shift][];
            else _dense = new Box[length];
        }

        public void Grow(int length)
        {
            if (_dense != null) Array.Resize(ref _dense, length);
            else Array.Resize(ref _pages, (length + Size - 1) >> Shift);
            Length = length;
        }

        public readonly ref Box this[int id]
        {
            get
            {
                if (_dense != null) return ref _dense[id];
                var page = _pages![id >> Shift] ??= new Box[Size];
                return ref page[id & (Size - 1)];
            }
        }
    }
    private BoxStore _boxes;
    private bool _all = true, _newSheet, _hasDeferred, _refreshVisible, _hasResolved;
    private int _body, _html;
    private bool _standardsMode;
    private Size _viewport;
    private const int MaxPseudoTextPerLayout = 1_048_576;
    private int _pseudoTextWork;
    private long _styles, _layouts, _paragraphs, _barriers, _paints, _visited, _batches;
    private bool _fullDamage = true;
    public float ScrollX { get; private set; }
    public float ScrollY { get; private set; }
    // Diagnostic stopwatch ticks for tools; never used for behavior.
    public long StyleTicks, LayoutTicks, RevealTicks;
    public DocumentMetrics Metrics(long frames) => new(_styles, _layouts, _paragraphs, _barriers, _paints, _visited, _batches, frames);
    public Size Viewport => _viewport;
    public float Dpr { get; private set; }
    private DocumentPreferences _preferences;
    public MediaViewport Media => new(_viewport.Width, _viewport.Height, Dpr, _preferences.ReducedMotion,
        _preferences.Colors?.Dark ?? false, _preferences.ForcedColors) { Colors = _preferences.Colors };
    public bool SetMediaPreferences(bool reducedMotion, bool darkScheme, bool forcedColors = false) =>
        SetMediaPreferences(new DocumentPreferences(reducedMotion, forcedColors, DocumentColors.Default(darkScheme)));

    internal bool SetMediaPreferences(DocumentPreferences preferences)
    {
        if (_preferences == preferences) return false;
        _preferences = preferences;
        Resize(_viewport, Dpr);
        return true;
    }
    private Rect Screen => new(0, 0, _viewport.Width, _viewport.Height);

    private readonly int _documentRoot;
    public Func<int,LayoutTree?>? FrameLayout;
    public LayoutTree ViewFor(int id) =>
        _documentRoot == 0 && FrameLayout != null && !_dom.Connected(id) && _dom.DocumentOwner(id) is > 0 and var root
            ? FrameLayout(root) ?? this : this;
    private bool InViewportTree(int id) => _documentRoot == 0 ? _dom.InComposition(id) :
        id == _documentRoot || _dom.DocumentOwner(id) == _documentRoot && _dom.InDocumentTree(id);

    public LayoutTree(DomTree dom, TextEngine text, PageCanvas canvas, Size viewport, float dpr = 1, int documentRoot = 0)
    {
        _documentRoot = documentRoot;
        _dom = dom;
        _text = text;
        _canvas = canvas;
        _viewport = viewport;
        Dpr = dpr;
        _boxes = new(dom.Count, documentRoot != 0);
        _css = new(dom, ContainerStyleAt, documentRoot == 0 ? null : dom.ShadowStyles(documentRoot))
            { GetScrollState = QueryScrollState, CapRatio = CapRatio };
        _css.UpdateMedia(Media);
        // The owning frame forwards only mutations in its own document.
        // Never subscribe a secondary viewport to the whole arena.
        if (documentRoot != 0) return;
        dom.Attached += id =>
        {
            if (_all || !dom.ComposedConnected(id)) return;
            _subtrees.Add(id);
            _style.Add(id);
            // Detached nodes may have changed without invalidating an active formatting context.
            MarkMoved(id);
        };
        dom.CompositionChanged += CompositionChanged;
        dom.StyleSheetsChanged += () => _newSheet = _all = true;
        dom.ScopeSheetsChanged += root =>
        {
            if (root == 0) _newSheet = _all = _fullDamage = true;
            else if (dom.ShadowHost(root) is > 0 and var host)
            {
                _scopes.Remove(root);
                _hostContexts.Remove(host);
                CompositionChanged(host);
            }
        };
        dom.ControlDetached += id =>
        {
            _controlText.Remove(id);
            _selectStart.Remove(id);
            _visibleOptions.Remove(id);
        };
        dom.FormValueChanged += FormValueChanged;
        dom.SelectorStateChanged += SelectorStateChanged;
        dom.TargetChanged += TargetChanged;
        dom.Changed += Changed;
    }

    public void FrameChanged(int id, DomChange kind, string? name)
    {
        if (!InViewportTree(id)) return;
        if (_boxes.Length < _dom.Count) _boxes.Grow(_dom.Count);
        if (kind == DomChange.Children || _dom.Tag(id) == "style" || _dom.Tag(_dom.Parent(id)) == "style")
        {
            _scopes.Clear();
            _hostContexts.Clear();
            _newSheet = _all = true;
        }
        else if (!_all)
        {
            _style.Add(id);
            _subtrees.Add(id);
            if (kind == DomChange.Text) Invalidate(_dom.FlatParent(id));
        }
        _fullDamage = true;
    }

    public BoxStyle ContainerStyleAt(int id) => (uint)id < _boxes.Length ? _boxes[id].Style : default;

    private void CompositionChanged(int host)
    {
        if (_all || !_dom.ComposedConnected(host)) return;
        // Do not walk a half-moved slot chain here. At the next style barrier
        // the same host may already have received several more light children.
        _changedCompositions.Add(host);
        _style.Add(host);
        _subtrees.Add(host);
    }

    private void InvalidateSelectors(int id)
    {
        _style.Add(id);
        if (_dom.HasShadow) _selectorSubtrees.Add(id);
        else _subtrees.Add(id);
    }

    // Measuring text often removes a trailing element, restyles it off-tree and
    // appends it back. Only defer the sibling selector pass. Attached still marks
    // the element and its descendants, and both mutations invalidate layout.
    private (int Parent, int Child, long Revision)? _removedTail;

    private void InvalidateChildSelectors(int parent)
    {
        if (_removedTail is { } tail)
        {
            _removedTail = null;
            if (tail.Parent == parent && _dom.TreeRevision == tail.Revision + 1 &&
                _dom.LastChild(parent) == tail.Child && !_dom.HasShadow)
            {
                // Detached edits can still change a preceding :has(+ ...) or
                // :has(~ ...) subject, even though the ordinals are identical.
                if (_css.RelationalSiblings) InvalidateRelations(tail.Child);
                return;
            }
            InvalidateSelectors(tail.Parent);
        }
        if (_dom.RemovedTail(parent) is > 0 and var child && !_dom.HasShadow &&
            !_css.UsesFilteredOrdinals && !_css.UsesFocusWithin)
            _removedTail = (parent, child, _dom.TreeRevision);
        else InvalidateSelectors(parent);
    }

    private void InvalidateShadowSelectors(int root)
    {
        _style.Add(_dom.ShadowHost(root));
        _selectorSubtrees.Add(root);
    }

    private void MarkMoved(int id)
    {
        if (id >= _boxes.Length) return;
        _boxes[id].Dirty = true;
        for (int child = _dom.FlatFirst(id); child >= 0; child = _dom.FlatNext(child)) MarkMoved(child);
    }

    public void Resize(Size size, float dpr = 1)
    {
        bool resized = _viewport != size || Dpr != dpr;
        if (Dpr != dpr) _inlineMetrics = default;
        _viewport = size;
        Dpr = dpr;
        if (_documentRoot == 0) _dom.ActivateLinkedStyles(Media);
        if (_css.UpdateMedia(Media)) _all = true;
        foreach (var scope in _scopes.Values)
            if (scope.UpdateMedia(Media)) _all = true;
        if (!resized) return;
        CloseChoiceMenu();
        _fullDamage = true;
        Invalidate(_documentRoot);
        foreach (int id in _fixed) Invalidate(id);
    }

    private sealed record ControlText(string Value, BoxStyle Style, float Width, TextLayout Layout);

    private void StateChanged(int id, bool branch = false)
    {
        if (_all || id <= 0 || !_dom.ComposedConnected(id)) return;
        if (_dom.HasShadow)
        {
            InvalidateHostContexts(id);
            if (_dom.ShadowScope(id) is >= 0 and var root) InvalidateShadowSelectors(root);
        }
        _style.Add(id);
        _subtrees.Add(id);
        InvalidateFollowing(id);
        InvalidateOrdinals(id);
        InvalidateRelations(id, branch);
    }

    private void FormValueChanged(int id)
    {
        if (!_dom.ComposedConnected(id)) return;
        if (_css.UsesControlState || _dom.HasShadow) StateChanged(id);
        InvalidateFormGroup(id);
        if (_dom.Tag(id) == "select" || _dom.Tag(id) == "input" && InputType(id) is "checkbox" or "radio")
        {
            if ((uint)id < _boxes.Length && _dom.Tag(id) == "select" &&
                _boxes[id].Style.Options?.Get("field-sizing") == "content") Invalidate(id);
            ChangedPixels(id);
            return;
        }
        if (_dom.Tag(id) is not ("input" or "textarea")) return;
        _controlText.Remove(id);
        Invalidate(id);
        ChangedPixels(id);
    }

    public int FormControlPosition(int id, Point point)
    {
        Ensure(true);
        if ((uint)id >= (uint)_boxes.Length || _dom.Tag(id) is not ("input" or "textarea")) return 0;
        var control = _controlText.TryGetValue(id, out var cached) ? cached : CreateControlText(id);
        var bounds = Bounds(id);
        if (bounds == default || !InversePoint(VisualMatrix(id), ref point)) return 0;
        var local = new Point(point.X - bounds.X - control.Style.PaddingLeft,
            point.Y - bounds.Y - control.Style.PaddingTop);
        return Math.Clamp(control.Layout.HitTest(local).Offset, 0, control.Value.Length);
    }

    public Rect FormControlTextBounds(int id, int start, int end)
    {
        Ensure(true);
        if ((uint)id >= (uint)_boxes.Length || _dom.Tag(id) is not ("input" or "textarea")) return default;
        var control = _controlText.TryGetValue(id, out var cached) ? cached : CreateControlText(id);
        int length = control.Value.Length;
        start = Math.Clamp(start, 0, length);
        end = Math.Clamp(end, start, length);
        var rect = control.Layout.GetCaretRect(new TextPosition(end));
        if (start != end)
        {
            _selection.Clear();
            control.Layout.GetSelectionRects(new TextRange(start, end), _selection);
            foreach (var part in _selection) rect = rect.Union(part);
        }
        var bounds = Bounds(id);
        return bounds == default ? default : VisualBounds(id, rect.Offset(bounds.X + control.Style.PaddingLeft, bounds.Y + control.Style.PaddingTop));
    }

    private ControlText CreateControlText(int id)
    {
        ref readonly var box = ref _boxes[id];
        var style = box.Style;
        float width = Math.Max(1, box.Local.Width - style.PaddingLeft - style.PaddingRight);
        string value = _dom.FormValue(id);
        bool multiline = _dom.Tag(id) == "textarea";
        if (!multiline && InputType(id) == "password") value = new string('\u2022', value.Length);
        var textStyle = style;
        if (value.Length == 0)
        {
            value = _dom.Attribute(id, "placeholder") ?? "";
            if (value.Length != 0 && CascadeAt(id).HasPseudo(CssCascade.PseudoTarget.Placeholder))
                textStyle = CascadeAt(id).ResolvePseudo(id, CssCascade.PseudoTarget.Placeholder, style).Style;
        }
        var layout = LayoutText(value, textStyle with
        {
            WhiteSpace = multiline ? string.Equals(_dom.Attribute(id,"wrap"),"off",StringComparison.OrdinalIgnoreCase) ? WhiteSpace.Pre : WhiteSpace.PreWrap : WhiteSpace.NoWrap
        }, width);
        return _controlText[id] = new(value, style, width, layout);
    }

    private void Changed(int id, DomChange kind, string? name)
    {
        if (_choiceMenu != null) DismissChangedMenu(id, kind, name);
        if(BackgroundOwners.Count!=0 && (kind==DomChange.Children || name is "slot" or "name"))BackgroundsChanged=true;
        if (_modals.Count != 0)
        {
            if (name == "open" && _dom.Attribute(id, "open") == null && _modals.Remove(id))
                _dom.SetSelectorState(id, DomTree.SelectorState.Modal, false);
            if (kind == DomChange.Children)
                for (int i = _modals.Count - 1; i >= 0; i--)
                    if (!_dom.ComposedConnected(_modals[i]))
                    {
                        _dom.SetSelectorState(_modals[i], DomTree.SelectorState.Modal, false);
                        _modals.RemoveAt(i);
                    }
        }
        if (_focus > 0 && (kind == DomChange.Children && !_dom.ComposedConnected(_focus) ||
            name == "inert" && _dom.Attribute(id, "inert") != null && _dom.FlatContains(id, _focus) ||
            name is "type" or "disabled" or "tabindex" or "href" or "controls" && !Focusable(_focus)))
        {
            int previous = _focus;
            _dom.FocusTarget = _focus = -1;
            if (_css.UsesFocusWithin || _dom.HasShadow) InvalidateBranches(previous, -1);
            if (_css.UsesFocus || _dom.HasShadow) StateChanged(previous);
            FocusChanged?.Invoke(previous, -1);
        }
        if (kind == DomChange.Children && _animations.Count > 0)
            foreach (int animated in _animations.Keys)
                if (!_dom.ComposedConnected(animated)) _animations.Remove(animated);
        if (!_dom.ComposedConnected(id)) return;
        if (_boxes.Length < _dom.Count) _boxes.Grow(Math.Max(_boxes.Length * 2, _dom.Count));
        int shadowRoot = _dom.ShadowScope(id);
        if (!_all && _dom.HasShadow)
        {
            // :host, ::part and ::slotted may cross the nearest scope boundary.
            // Resolve from that host, keeping other component trees intact.
            if (shadowRoot >= 0 && (kind != DomChange.Attribute || !_scopes.TryGetValue(shadowRoot, out var scope) ||
                scope.Relational || scope.UsesFilteredOrdinals || scope.AffectsDescendants(name!) ||
                name is "slot" or "name" or "part" or "exportparts" or "dir" or "open" or "disabled"))
                InvalidateShadowSelectors(shadowRoot);
            // The host itself is always recomputed. Cascade changes are
            // propagated by Resolve, including inherited custom properties.
            // Only force the inner tree for selectors that can cross it.
            if (_dom.ShadowRootOf(id) is >= 0 and var innerRoot &&
                (kind != DomChange.Attribute || !_scopes.TryGetValue(innerRoot, out var inner) ||
                 inner.AffectsDescendants(name!) || inner.Relational || inner.UsesFilteredOrdinals ||
                 inner.UsesControlState || name is "part" or "exportparts" or "slot" or "dir" or "lang" or "inert"))
                InvalidateShadowSelectors(innerRoot);
        }
        if (!_all && _visibleOptions.Count != 0 && (kind != DomChange.Attribute ||
            name is "label" or "hidden" or "disabled" or "selected" or "multiple" or "size"))
        {
            int owner = id;
            while (owner > 0 && _dom.Tag(owner) != "select")
            {
                if (_dom.Tag(owner) == "option") _controlText.Remove(owner);
                owner = _dom.Parent(owner);
            }
            if (owner > 0)
            {
                Invalidate(owner);
                if (_css.UsesControlState) StateChanged(owner);
            }
        }
        if (!_all)
        {
            InvalidateRelations(id, changedAttribute: kind == DomChange.Attribute ? name : null);
            InvalidateOrdinals(id);
            if (_dom.HasShadow) InvalidateHostContexts(id, name);
            if (kind != DomChange.Attribute || name == "dir") InvalidateAutomaticDirection(_dom.IsElement(id) ? id : _dom.FlatParent(id));
            if (kind != DomChange.Attribute || name is "required" or "disabled" or "readonly" or "type" or "value" or
                "selected" or "multiple" or "size" or "form" or "name" or "min" or "max" or "step" or "minlength" or
                "maxlength" or "pattern" or "checked" or "id") InvalidateFormGroup(id);
        }
        if (_dom.IsSvg(id))
        {
            SvgChanged(id, name);
            if (_dom.Tag(id) != "svg" || _dom.IsSvg(_dom.FlatParent(id))) return;
        }
        if (kind == DomChange.Attribute)
        {
            _style.Add(id);
            if (_dom.Tag(id) is "input" or "textarea" && name is "width" or "height" or "size" or "cols" or "rows")
                Invalidate(id);
            if ((_dom.Tag(id) is "input" or "textarea") && (name is "value" or "type" or "readonly" or "disabled" or "placeholder" or "wrap" or "checked"))
                FormValueChanged(id);
            if (name == "alt" && _dom.Tag(id) == "img" && !_images.ContainsKey(id)) Image(id, null);
            if (name == "open" && _dom.Tag(id) is "details" or "dialog")
            {
                _subtrees.Add(id);
                Invalidate(id);
            }
            if (name is "start" or "reversed" && _dom.Tag(id) == "ol") Invalidate(id);
            if (name == "value" && _dom.Tag(id) == "li") Invalidate(_dom.FlatParent(id));
            if (name is "cellpadding" or "border" && _dom.Tag(id) == "table") _subtrees.Add(id);
            if (name is "rowspan" or "colspan" or "span" && _dom.Tag(id) is "td" or "th" or "col" or "colgroup") Invalidate(id);
            if (_css.UsesControlState && name is "disabled" or "required" or "selected" or "type" or "href" or "multiple" or "size" or
                "value" or "min" or "max" or "step" or "minlength" or "maxlength" or "name" or "form" or "pattern" or "contenteditable")
                StateChanged(id);
            if (shadowRoot < 0 && _css.AffectsDescendants(name!))
            {
                InvalidateSelectors(id);
                InvalidateFollowing(id);
            }
            if (name is "width" or "height" && _dom.Tag(id) is "canvas" or "img" or "iframe" or "video") Invalidate(id);
        }
        else
        {
            int parent = kind == DomChange.Text ? _dom.FlatParent(id) :
                id == shadowRoot ? _dom.ShadowHost(shadowRoot) : id;
            if (shadowRoot < 0 && _dom.Tag(parent) == "style") _newSheet = _all = true;
            if (_dom.Tag(parent) == "textarea") FormValueChanged(parent);
            if (!_all && shadowRoot < 0 && (_css.Structural || _css.AdjacentDepth > 0 && kind == DomChange.Children))
            {
                // Insertion/removal changes sibling ordinals. Changes to :empty on
                // the container can additionally affect its following siblings.
                if (kind == DomChange.Children) InvalidateChildSelectors(parent);
                else InvalidateSelectors(parent);
                if (_css.Structural) InvalidateFollowing(parent);
            }
            if (_dom.Tag(parent) == "details" && kind == DomChange.Children ||
                parent >= 0 && _boxes[parent].Style.Options?.Get("margin-trim") is not (null or "none"))
            {
                _style.Add(parent);
                _subtrees.Add(parent);
            }
            if (kind == DomChange.Text && (CanUpdateCell(parent) || CanUpdateGridText(parent)))
            {
                _layout.Add(parent);
                _boxes[parent].Dirty = true;
                if (_boxes[parent].Style.Clip) ChangedPixels(parent);
                else _fullDamage = true; // unbreakable runs can overhang the cell horizontally
            }
            else Invalidate(parent);
        }
    }

    private void InvalidateFollowing(int id)
    {
        int remaining = _css.AdjacentDepth;
        while (remaining > 0 && (id = _dom.FlatNext(id)) >= 0)
        {
            if (!_dom.IsElement(id)) continue;
            if (_css.MayDependOnSibling(id)) InvalidateSelectors(id);
            remaining--;
        }
    }

    public void ChangedPixels(int id)
    {
        if (id == _html || id == _body || (uint)id < _boxes.Length &&
            _boxes[id].Style.Display is BoxDisplay.ColumnGroup or BoxDisplay.Column or BoxDisplay.Row) _fullDamage = true;
        if (!_fullDamage && (uint)id < _boxes.Length)
        {
            if (Slices(id) != null) _fullDamage = true;
            else DamageInk(id, EffectBounds(Bounds(id), _boxes[id].Style));
        }
    }

    private void DamageInk(int id, Rect bounds)
    {
        bool overlay = false;
        for (int i = id; (uint)i < _boxes.Length && _boxes[i].Measured; i = _boxes[i].Owner)
        {
            ref readonly var parent = ref _boxes[i];
            if (_usesFilters && parent.Style.Filter is { } filter) bounds = filter.Inflate(bounds);
            if (_usesFilters && parent.Style.BackdropFilter is { } backdropFilter) bounds = backdropFilter.Inflate(bounds);
            if (parent.Style.MatrixRequired) bounds = bounds.TransformBounds(LocalMatrix(i, Bounds(i)));
            if (parent.Style.Fixed) { overlay = true; break; }
            if (i == _documentRoot || parent.Owner == i) break;
        }
        Damage(bounds.Inflate(1), overlay);
    }

    public void Image(int id, Bitmap? image)
    {
        bool fallbackChanged = _alt.Remove(id) || image == null && _dom.Tag(id) == "img" &&
            _dom.Attribute(id, "alt") is { Length: > 0 };
        if (image == null) _images.Remove(id);
        else _images[id] = image;
        // new Image() can finish before it has ever been inserted. Its pixels
        // remain available to drawImage, but there is no layout box to dirty.
        if ((uint)id >= (uint)_boxes.Length || !InViewportTree(id)) return;
        ref readonly var s = ref _boxes[id].Style;
        if (fallbackChanged || (s.Width ?? s.WidthFraction ?? (s.WidthSpecified ? null : Dimension(id, "width"))) is null ||
            (s.Height ?? s.HeightFraction ?? (s.HeightSpecified ? null : Dimension(id, "height"))) is null) Invalidate(id);
        else ChangedPixels(id);
    }

    private static bool IsGrid(BoxDisplay role) => role is BoxDisplay.Grid or BoxDisplay.InlineGrid;

    // Grids and tables share constraints across siblings. Walk to the outermost
    // affected formatting context, crossing inline placeholders to their paragraph.
    private int FormattingDependency(int id)
    {
        int owner = id;
        for (int p = id; p >= 0; p = _dom.FlatParent(p))
        {
            ref readonly var style = ref _boxes[p].Style;
            if (IsGrid(style.Display) || IsFlex(style.Display) || style.Display == BoxDisplay.Table || _boxes[p].Complex ||
                _boxes[p].Flow is FragmentFlow || style.Flow?.Columns == true) owner = p;
            if (style.Fixed) break;
        }
        while (owner > 0 && _boxes[owner].Style.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock or BoxDisplay.InlineGrid or BoxDisplay.InlineFlex or BoxDisplay.Contents && !_boxes[owner].Style.Fixed)
            owner = _dom.FlatParent(owner);
        for (int p = id; p != owner; p = _dom.FlatParent(p)) _boxes[p].Dirty = true;
        return owner;
    }

    private void Invalidate(int id)
    {
        while (id > 0 && _boxes[id].Style.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock or BoxDisplay.InlineGrid or BoxDisplay.InlineFlex or BoxDisplay.Contents && !_boxes[id].Style.Fixed)
        {
            _boxes[id].Dirty = true;
            id = _dom.FlatParent(id);
        }
        if (id < 0) return;
        if (_hasTables || _hasGrids || _hasFragments) id = FormattingDependency(id);
        ref var box = ref _boxes[id];
        box.Dirty = true;
        _layout.Add(id);
        _refreshVisible = true;
        // An explicit clipped box cannot move later rows when only its contents change.
        if (box.Measured && box.Style.Clip && box.Style.Height.HasValue) ChangedPixels(id);
        else DamageSubtree(id);
    }

    private static BoxStyle GeometryKey(in BoxStyle style) => style with
    {
        ClipPath = null, Motion = null, Radius = default, MaskStack = null, ImageStack = null,
        Fit = default, Placement = default, ImportantOpacity = false, ImportantTransform = false, HasTransform = false,
        OutlineWidth = 0, OutlineOffset = 0, OutlineStyle = default, OutlineColor = default, AuthorOutline = false, DecorationColor = default, DecorationStyle = default, TextShadow = default,
        Invisible = false, IgnorePointer = false, Foreground = default, Background = default, Image = null, Backdrop = null, Mask = null, Filter = null, BackdropFilter = null, Animation = null, Decoration = default, Shadow = default, Opacity = 1,
        Transform = default, TransformOrigin = default, Transitions = null, OverflowX = default, OverflowY = default
    };

    private CssCascade ShadowCascade(int root)
    {
        if (!_scopes.TryGetValue(root, out var scope))
        {
            _scopes[root] = scope = new(_dom, ContainerStyleAt, _dom.ShadowStyles(root), _dom.ShadowHost(root))
                { GetScrollState = QueryScrollState, CapRatio = CapRatio };
            scope.UpdateMedia(Media);
            if (scope.UsesHostContext) _hostContexts.Add(_dom.ShadowHost(root));
        }
        return scope;
    }

    private void Resolve(int id, bool descend, bool selectors = false)
    {
        int parent = _dom.FlatParent(id);
        ref var box = ref _boxes[id];
        var before = box.Style;
        var cascadeForNode = _css;
        if (_dom.ShadowScope(id) is >= 0 and var scope) cascadeForNode = ShadowCascade(scope);
        int root = _dom.ShadowRootOf(id);
        var hostScope = root >= 0 ? ShadowCascade(root) : null;
        if (!descend)
        {
            descend = _subtrees.Contains(id);
            selectors |= _selectorSubtrees.Contains(id);
            if (hostScope != null)
            {
                // Exported parts can be forwarded through several roots.
                // Assigned light nodes still use the outer cascade. Ordinary
                // inheritance is propagated below by the computed style diff.
                descend |= selectors && cascadeForNode.HasPartRules;
                selectors = _selectorSubtrees.Contains(root) ||
                    selectors && (hostScope.UsesHostContext || _dom.HasAssignedChildren(id));
            }
        }
        cascadeForNode.HostScope = hostScope;
        if (_dom.HasShadow) cascadeForNode.CascadeForElement ??= CascadeAt;
        DetailsStyle? details = null;
        if (_detailsStyles != null && parent > 0 && !_dom.IsPrimarySummary(id))
            _detailsStyles.TryGetValue(parent, out details);
        var after = parent >= 0
            ? cascadeForNode.Compute(id, in (details != null ? ref details.Style : ref _boxes[parent].Style), out bool variablesChanged)
            : cascadeForNode.Compute(id, new BoxStyle(), out variablesChanged);
        if (hostScope != null) hostScope.HostVariables = cascadeForNode.EnvironmentAt(id);
        if (_dom.Tag(id) == "input" && InputType(id) == "hidden") after = after with { Display = BoxDisplay.None };
        bool entering = before.Display == BoxDisplay.None && after.Display != BoxDisplay.None;
        var source = entering && cascadeForNode.HasStartingStyle && after.Transitions != null
            ? cascadeForNode.StartingStyle(id, parent >= 0 ? _boxes[parent].Style : new BoxStyle()) : before;
        after = TransitionStyle(id, source, after, entering && source.Display != BoxDisplay.None);
        after = ApplyWebEffect(id, after);
        if (after.Fixed && !_dom.PopoverOpen(id) && !_dom.Modal(id) && _dom.FullscreenElement != id) after = LocalizeFixed(after, parent);
        if (after.Options?.Get("anchor-name") is not (null or "none"))
        {
            if (_anchorCandidates.Count < 4096) _anchorCandidates.Add(id);
        }
        else _anchorCandidates.Remove(id);
        _usesFilters |= after.Filter != null || after.BackdropFilter != null;
        UsesBackdrop |= after.BackdropFilter != null;
        if ((_dom.Tag(id) == "li" || _dom.IsPrimarySummary(id)) &&
            (after.Marker != MarkerType.None || cascadeForNode.HasPseudo(CssCascade.PseudoTarget.Marker)))
            _hasDeferred = _refreshVisible = true;
        descend |= variablesChanged;
        if (descend && _dom.IsSvg(id) && _vectors.Remove(id)) ChangedPixels(id);
        if (box.Measured && after.Flow?.Edges is { } edges)
        {
            float basis = box.Available;
            if (parent >= 0 && IsFlex(_boxes[parent].Style.Display))
            {
                ref readonly var flex = ref _boxes[parent];
                basis = Math.Max(0, flex.Local.Width - flex.Style.PaddingLeft - flex.Style.PaddingRight);
            }
            after = edges.Resolve(after, basis);
        }
        // Reserve one UA disclosure line without inserting a synthetic DOM child.
        if (_dom.HasDefaultSummary(id))
        {
            after = after with { PaddingTop = after.PaddingTop + after.LineHeight };
            _hasDeferred = _refreshVisible = true;
        }
        else if (after.Display == BoxDisplay.Block && after.Marker != MarkerType.None && _dom.IsPrimarySummary(id))
            after = after with { PaddingLeft = after.PaddingLeft + after.FontSize * 1.25f };
        if (after.Display == BoxDisplay.Contents)
        {
            if (id == _html) after = after with { Display = BoxDisplay.Block };
            else if (_dom.Tag(id) is "canvas" or "img" or "video" or "iframe" or "input" or "textarea" or "select")
                after = after with { Display = BoxDisplay.None };
            else
            {
                _hasContents = true;
                box.Local = Rect.Empty;
                box.Measured = false;
                box.Flow = null;
            }
        }
        int formattingParent = parent;
        while (formattingParent >= 0 && _boxes[formattingParent].Style.Display == BoxDisplay.Contents)
            formattingParent = _dom.FlatParent(formattingParent);
        bool gridChild = formattingParent >= 0 && (IsGrid(_boxes[formattingParent].Style.Display) || IsFlex(_boxes[formattingParent].Style.Display));
        if (_all) box.Complex = box.AbsolutePath = box.FloatPath = false;
        var position = Position(after);
        _hasSticky |= position == BoxPosition.Sticky;
        // A false positive after a removal just retains ordinary hit testing
        // until the next complete style pass. Include non-scrolling auto boxes
        // because overscroll-behavior can still stop the chain there.
        if (!_hasNestedWheelPort && id != _html && id != _documentRoot)
            _hasNestedWheelPort = after.Overflow >= OverflowMode.Auto || _dom.Tag(id) == "select" && IsListBox(id, SelectRows(id));
        if (!_hasHiddenWheelPort && after.OverflowY >= OverflowMode.Auto && id != _html && id != _documentRoot)
            _hasHiddenWheelPort = ScrollBarWidth(after) == 0;
        bool floating = !gridChild && Floating(after);
        if ((gridChild || floating || position is BoxPosition.Absolute or BoxPosition.Fixed) &&
            after.Display is BoxDisplay.Inline or BoxDisplay.InlineBlock or BoxDisplay.InlineGrid or BoxDisplay.InlineFlex && _dom.IsElement(id))
        {
            // Blockification changes layout of the positioned box, but its
            // hypothetical position still belongs to the original inline row.
            if (position is BoxPosition.Absolute or BoxPosition.Fixed && !gridChild &&
                after.Flow is { Top.Unit: SizeUnit.Auto, Bottom.Unit: SizeUnit.Auto } or { Left.Unit: SizeUnit.Auto, Right.Unit: SizeUnit.Auto })
                after = after with { Flow = after.Flow with { InlineStaticPosition = true } };
            after = after with { Display = after.Display switch { BoxDisplay.InlineGrid => BoxDisplay.Grid, BoxDisplay.InlineFlex => BoxDisplay.Flex, _ => BoxDisplay.Block } };
        }
        if (details != null && (details.Style.Display == BoxDisplay.None || details.Style.Options?.Get("content-visibility") == "hidden") ||
            _dom.Tag(parent) == "details" && _dom.Attribute(parent, "open") == null && !_dom.IsPrimarySummary(id))
            after = after with { Display = BoxDisplay.None };
        if (parent >= 0 && (floating || position is BoxPosition.Relative or BoxPosition.Sticky or BoxPosition.Absolute))
            MarkFlow(parent, position, after.Flow?.FixedOwner ?? -1);
        if (floating)
        {
            // Make ordinary ancestors participate in the same float context.
            // Flex/grid items and BFC roots contain their own exclusions.
            for (int p = parent; p >= 0; p = _dom.FlatParent(p))
            {
                ref var container = ref _boxes[p];
                if (container.FloatPath) break;
                container.Complex = container.FloatPath = true;
                if (p == _html || p == _documentRoot || IsFormattingRoot(container.Style)) break;
                int next = _dom.FlatParent(p);
                if (next >= 0 && (IsGrid(_boxes[next].Style.Display) || IsFlex(_boxes[next].Style.Display))) break;
            }
        }
        _styles++;
        bool changed = !_all && before != after;
        bool effect = false;
        if (changed)
        {
            effect = before.Transform != after.Transform || before.TransformOrigin != after.TransformOrigin ||
                before.HasTransform != after.HasTransform || before.Clip != after.Clip || before.Filter != after.Filter ||
                before.ClipPath != after.ClipPath || before.Motion != after.Motion || before.Radius != after.Radius ||
                before.Opacity != after.Opacity || before.Mask != after.Mask || before.MaskStack != after.MaskStack;
            if (_style.Count == 1 && _style.Contains(id) && _layout.Count == 0 && _subtrees.Count == 0 && _selectorSubtrees.Count == 0 &&
                box.Measured && !box.Inline && box.Owner == parent && parent > 0 &&
                _boxes[parent].Flow is FragmentFlow { AtomicColumns: true } columns && (uint)box.Slot < columns.Rows.Count &&
                columns.Rows[box.Slot].Node == id && before.HeightSize != after.HeightSize &&
                (before with { HeightSize = after.HeightSize }) == after)
                _columnHeightEdit = id;
            if (before.Display != after.Display || Position(before) != position || Floating(before) != floating && !gridChild)
            {
                box.Measured = false;
                Invalidate(parent);
            }
            else if (before.MarginTop != after.MarginTop || before.MarginBottom != after.MarginBottom)
            {
                box.Dirty = true;
                Invalidate(parent);
            }
            else if (GeometryKey(before) != GeometryKey(after) ||
                UsesEllipsis(before) != UsesEllipsis(after) ||
                before.Clip != after.Clip && (gridChild || _hasFragments))
            {
                DamageSubtree(id);
                Invalidate(id);
            }
            else if (effect) DamageEffectBounds(id);
            else ChangedPixels(id);
        }
        box.Style = after;
        if (_dom.Tag(id) == "details" && ResolveDetails(id, cascadeForNode, after))
        {
            descend = true;
            if (!_all) Invalidate(id);
        }
        if (!_all && _dom.IsElement(id)) InvalidatePseudoStyles(cascadeForNode, id);
        byte oldText = box.GeneratedText;
        box.GeneratedText = 0;
        if ((cascadeForNode.HasPseudoRules || _generatedBoxes.Count != 0) && _dom.IsElement(id))
        {
            ResolvePseudoBox(cascadeForNode, id, true);
            ResolvePseudoBox(cascadeForNode, id, false);
        }
        // Inline owners share the surrounding paragraph, while atomic and
        // block owners retain their own paragraph, even without DOM children.
        if (!_all && (oldText | box.GeneratedText) != 0) Invalidate(id);
        if(after.Backdrop!=null)
        {
            BackgroundOwners.Add(id);
            BackgroundsChanged=true;
        }
        else if(before.Backdrop!=null && BackgroundOwners.Remove(id))BackgroundsChanged=true;
        if(before.Display!=after.Display && BackgroundOwners.Count!=0)BackgroundsChanged=true;
        if (after.Fixed) _fixed.Add(id);
        else if (_fixed.Remove(id)) _fixedOrigins.Remove(id);
        if (position == BoxPosition.Absolute && after.Display != BoxDisplay.None && after.Grid?.ZIndex > 0)
        {
            if (_positiveAbsolute.Count < 4096) _positiveAbsolute.Add(id);
        }
        else if (Position(before) == BoxPosition.Absolute && before.Grid?.ZIndex > 0) _positiveAbsolute.Remove(id);
        if (changed)
        {
            if (effect || before.Shadow != after.Shadow || before.TextShadow != after.TextShadow || before.OutlineExtent != after.OutlineExtent)
            {
                PropagateOverflow(id);
                _refreshVisible = true;
            }
            if (effect) DamageEffectBounds(id);
            else ChangedPixels(id);
        }
        bool reanchor = !_all && ((Position(before) != position || PositionedContainer(before) != PositionedContainer(after)) && box.AbsolutePath ||
            FixedContainer(before) != FixedContainer(after));
        descend |= before.Options?.Get("direction") != after.Options?.Get("direction");
        // rem/rlh references can cross descendants with an explicit font or line height.
        descend |= id == _html && (before.FontSize != after.FontSize || before.LineHeight != after.LineHeight);
        descend |= _css.UsesContainers && (before.ContainerName != after.ContainerName ||
            before.ContainerInline != after.ContainerInline || before.WidthSize != after.WidthSize ||
            before.PaddingLeft != after.PaddingLeft || before.PaddingRight != after.PaddingRight ||
            before.MarginLeft != after.MarginLeft || before.MarginRight != after.MarginRight ||
            before.BorderBox != after.BorderBox || before.MinWidthSize != after.MinWidthSize || before.MaxWidthSize != after.MaxWidthSize);
        bool cascade = descend || reanchor || before.Backdrop!=after.Backdrop && cascadeForNode.InheritsBackground ||
            before.ImageStack != after.ImageStack && cascadeForNode.InheritsBackground ||
            before.BackdropFilter != after.BackdropFilter ||
            before.OverflowX != after.OverflowX || before.OverflowY != after.OverflowY ||
            IsGrid(before.Display) != IsGrid(after.Display) || IsFlex(before.Display) != IsFlex(after.Display) ||
            before.Flow != after.Flow && _css.FlowMayInherit ||
            before.ContainerInline != after.ContainerInline || before.WidthSize != after.WidthSize || before.Ratio != after.Ratio ||
            _css.GridMayInherit && before.Grid != after.Grid ||
            before.UsesDefaultText != after.UsesDefaultText || before.LightDefaults != after.LightDefaults ||
            before.TextShadow != after.TextShadow || before.Invisible != after.Invisible || before.IgnorePointer != after.IgnorePointer || before.Foreground != after.Foreground || before.FontSize != after.FontSize ||
            before.LineHeight != after.LineHeight || before.LineScale != after.LineScale || before.FontWeight != after.FontWeight || before.FontList != after.FontList ||
            before.LetterSpacing != after.LetterSpacing || before.WordSpacing != after.WordSpacing ||
            before.WordBreak != after.WordBreak || before.OverflowWrap != after.OverflowWrap || before.TextIndent != after.TextIndent ||
            !Equals(before.Visual, after.Visual) || !Equals(before.Options, after.Options) ||
            before.Inert != after.Inert || before.ContainerScroll != after.ContainerScroll ||
            before.VerticalOffset != after.VerticalOffset || before.Resize != after.Resize ||
            before.FontStyle != after.FontStyle || before.Family != after.Family || before.WhiteSpace != after.WhiteSpace || before.Marker != after.Marker ||
            before.Align != after.Align || before.Vertical != after.Vertical || before.CaptionBelow != after.CaptionBelow ||
            before.Collapse != after.Collapse || before.SpacingX != after.SpacingX || before.SpacingY != after.SpacingY;
        if ((cascade || selectors) && !_dom.IsSvg(id))
            for (int child = _dom.FlatFirst(id); child >= 0; child = _dom.FlatNext(child)) Resolve(child, descend || reanchor, selectors);
        if (reanchor) Invalidate(parent); // also invalidate a newly discovered outer containing block
    }

    // A recursive resolve already visits the complete flat subtree. Processing
    // individual queued children again can also apply stale inherited values
    // when a child happened to be queued before its parent.
    private bool CoveredByStyleSubtree(int id)
    {
        if (_style.Count < 2 || _subtrees.Count == 0 && _selectorSubtrees.Count == 0) return false;
        bool sameScope = _selectorSubtrees.Count != 0;
        for (int parent = _dom.FlatParent(id); parent >= 0; parent = _dom.FlatParent(parent))
        {
            if (_subtrees.Contains(parent) && _style.Contains(parent)) return true;
            if (!sameScope) continue;
            int root = _dom.ShadowRootOf(parent);
            if (_selectorSubtrees.Contains(root < 0 ? parent : root) && _style.Contains(parent)) return true;
            sameScope = root < 0;
        }
        return false;
    }

    // A geometry getter drains dirty dependencies, but never executes tasks or submits a frame.
    public void Ensure(bool synchronous = false)
    {
        if (_documentRoot == 0) _dom.FlushLinkedStyles();
        if (_removedTail is { } tail)
        {
            _removedTail = null;
            if (!_all) InvalidateSelectors(tail.Parent);
        }
        if (_contextChanges.Count != 0) FlushHostContexts();
        if (_refreshVisible || _all || _style.Count != 0 || _layout.Count != 0) _primaryScrollPort = null;
        if (!_all && _style.Count == 0 && _layout.Count == 0)
        {
            // A paint-only animation can bring deferred text into view.
            if (_refreshVisible) RevealViewport();
            return;
        }
        _pseudoTextWork = 0;
        if (synchronous) _barriers++;
        _flowWork = 8_000_000;
        _floatWork = 1_000_000;
        _columnHeightEdit = -1;
        if (_boxes.Length < _dom.Count) _boxes.Grow(_dom.Count);
        // A blocking script can read geometry before <body> has been parsed.
        if (_all || _layout.Contains(_documentRoot) || _layout.Contains(_html))
        {
            _html = _dom.ChildWithTag(_documentRoot,"html");
            _body = _dom.ChildWithTag(_html,"body");
            bool standards = _dom.ChildWithTag(_documentRoot, "#doctype") >= 0;
            if (standards != _standardsMode) _all = true;
            _standardsMode = standards;
        }
        if (_all)
        {
            if (_newSheet)
            {
                if (_documentRoot == 0) _dom.CollectStyleSheets();
                _scrollQueries?.Clear();
                _css = new(_dom, ContainerStyleAt, _documentRoot == 0 ? null : _dom.ShadowStyles(_documentRoot))
                    { GetScrollState = QueryScrollState, CapRatio = CapRatio };
                _css.UpdateMedia(Media);
                _newSheet = false;
            }
            RefreshFontSelection();
            _detailsStyles?.Clear();
            _fixed.Clear();
            _positiveAbsolute.Clear();
            _fixedOrigins.Clear();
            _hasSticky = false;
            _hasNestedWheelPort = false;
            _hasHiddenWheelPort = false;
            _anchorCandidates.Clear();
            _usesFilters = false;
            UsesBackdrop = false;
            _refreshVisible = true;
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            Resolve(_documentRoot, true);
            long resolved = System.Diagnostics.Stopwatch.GetTimestamp();
            StyleTicks += resolved - started;
            Measure(_documentRoot, _viewport.Width, _viewport.Height);
            LayoutTicks += System.Diagnostics.Stopwatch.GetTimestamp() - resolved;
            _all = false;
            _hasResolved = true;
            _fullDamage = true;
        }
        else
        {
            long started = System.Diagnostics.Stopwatch.GetTimestamp();
            foreach (int host in _changedCompositions)
            {
                if (!InViewportTree(host)) continue;
                MarkMoved(host);
                Invalidate(host);
            }
            foreach (int id in _style)
                if (InViewportTree(id) && !CoveredByStyleSubtree(id)) Resolve(id, _subtrees.Contains(id));
            long resolved = System.Diagnostics.Stopwatch.GetTimestamp();
            StyleTicks += resolved - started;
            foreach (int id in _layout)
            {
                ref var box = ref _boxes[id];
                if (!box.Dirty || !InViewportTree(id)) continue;
                if (CanUpdateGridText(id)) UpdateGridText(id);
                else if (box.Style.Display == BoxDisplay.Cell && CanUpdateCell(id)) UpdateCell(id);
                else if (box.Style.Fixed) MeasureFixed(id);
                else if (id == _documentRoot) Measure(id, _viewport.Width, _viewport.Height);
                else if (box.Measured && !box.Inline && box.Style.Display != BoxDisplay.None)
                {
                    Measure(id, box.Available, box.AvailableHeight);
                    PropagateHeight(id);
                }
            }
            LayoutTicks += System.Diagnostics.Stopwatch.GetTimestamp() - resolved;
        }
        _style.Clear();
        _subtrees.Clear();
        _selectorSubtrees.Clear();
        _changedCompositions.Clear();
        _layout.Clear();
        if (_fixed.Count > 0 || _fixedPaint.Count > 0 || _positiveAbsolute.Count > 0 || _layeredAbsolute.Count > 0)
        {
            OrderFixed();
            foreach (int id in _fixedPaint)
                if (_boxes[id].Style.Options?.AnchorDependent == true || NeedsStaticPosition(_boxes[id].Style))
                    MeasureFixed(id, FixedPlaceholder(id));
        }
        float previousX = ScrollX, previousY = ScrollY;
        _horizontalExtent = null;
        UpdateShortPageOverflow();
        if (ScrollX > 0) ScrollX = ClampX(ScrollX);
        ScrollY = Math.Clamp(ScrollY, 0, Math.Max(0, ContentHeight - _viewport.Height));
        if (previousY != ScrollY || previousX != ScrollX) { _viewportMoved = _refreshVisible = true; Scrolled?.Invoke(0); }
        if (_scrolled is { Count: > 0 }) ClampScrolled();
        if (_refreshVisible) RevealViewport();
        RefreshScrollQueries();
    }

    public void Recalculate()
    {
        _newSheet = _all = _forceEager = true;
        try { Ensure(); }
        finally { _forceEager = false; }
    }

    // Resolve horizontal overflow lazily. Vertical-only pages never walk the extra rows.
    private float? _horizontalExtent;
    private float ClampX(float x)
    {
        if (!float.IsFinite(x) || x <= 0) return 0;
        _horizontalExtent ??= RightEdge(_documentRoot, 0);
        return Math.Min(x, Math.Max(0, _horizontalExtent.Value - _viewport.Width));
    }

    private float RightEdge(int id, float origin, bool port = false)
    {
        ref var box = ref _boxes[id];
        if (!port && (box.Style.Fixed || box.Style.Display == BoxDisplay.None)) return origin;
        float left = port ? 0 : origin + box.Local.X + box.Style.TranslateX + box.Style.TranslateXFraction * box.Local.Width;
        float right = left + box.Local.Width;
        if ((port || !box.Style.Clip) && box.Flow is { } flow)
        {
            for (int i = 0; i < flow.Rows.Count; i++)
            {
                var row = flow.Rows[i];
                float offset = left + box.Style.PaddingLeft + flow.Left(i);
                if (row.Inline == null) right = Math.Max(right, RightEdge(row.Node, offset));
                else foreach (int child in row.Inline.Objects) right = Math.Max(right, RightEdge(child, offset));
            }
        }
        if (!port && box.Style.MatrixRequired)
        {
            if (box.Style.CssZoom != 1) right = left + (right - left) * box.Style.CssZoom;
            var local = new Rect(left, 0, box.Local.Width, box.Local.Height);
            right = Math.Max(right, local.TransformBounds(BoxMatrix(box.Style, local)).Right);
            if (box.Style.Motion?.Path != null && box.Owner != id)
            {
                var owner = _boxes[box.Owner];
                var reference = new Rect(origin - owner.Style.PaddingLeft, 0, owner.Local.Width, owner.Local.Height);
                right = Math.Max(right, local.TransformBounds(BoxMatrix(box.Style, local) * PathMatrix(box.Style, local, reference, owner.Style.Radius)).Right);
            }
        }
        return right;
    }

    public void Scroll(float y) => Scroll(ScrollX, y);

    public void Scroll(float x, float y, bool snap = true, bool directional = false)
    {
        Ensure(true);
        float left = ClampX(x);
        float next = Math.Clamp(float.IsFinite(y) ? y : 0, 0, Math.Max(0, ContentHeight - _viewport.Height));
        if (next == ScrollY && left == ScrollX) return;
        if (snap && _html > 0 && _boxes[_html].Style.Options?.Get("scroll-snap-type") is { } type and not "none")
        {
            var snapped = SnapPoint(_html, new Point(ScrollX, ScrollY), new Point(left, next), type, directional);
            left = ClampX(snapped.X);
            next = Math.Clamp(snapped.Y, 0, Math.Max(0, ContentHeight - _viewport.Height));
            if (next == ScrollY && left == ScrollX) return;
        }
        ScrollX = left;
        ScrollY = next;
        _viewportMoved = true;
        _primaryScrollPort = null;
        RevealViewport();
        RefreshScrollQueries();
        Scrolled?.Invoke(0);
    }

    private static float OuterHeight(in Box b) => Math.Max(0, b.Local.Height * b.Style.CssZoom + b.Style.MarginTop + AfterMargin(b) +
        (b.Flow is TableFlow table ? table.CaptionHeight : 0));
    private static float TransformOverflow(in Box b)
    {
        if (!b.Style.MatrixRequired) return 0;
        var mapped = b.Local.TransformBounds(BoxMatrix(b.Style, b.Local));
        float extra = Math.Max(0, Math.Max(b.Local.Top - mapped.Top, mapped.Bottom - b.Local.Bottom));
        if (b.Style.Motion?.Path != null) extra += b.AvailableHeight + mapped.Width + mapped.Height + Math.Abs(b.Local.Y);
        return extra;
    }

    private static float Overflow(in Box b) => TransformOverflow(b) + EffectOverflow(b.Style) +
        (b.Style.Filter is { } filter ? Math.Max(0,filter.Inflate(b.Local).Height-b.Local.Height) : 0) +
        (b.Style.BackdropFilter is { } backdropFilter ? Math.Max(0,backdropFilter.Inflate(b.Local).Height-b.Local.Height) : 0) +
        Math.Abs(b.Style.TranslateY + b.Style.TranslateYFraction * b.Local.Height) + Math.Abs(Math.Min(0, b.Style.MarginTop)) +
        Math.Abs(Math.Min(0, b.Style.MarginBottom)) + (b.Style.Clip ? 0 : b.Flow is null ? b.DeferredExtent :
            b.Flow.Overhang + Math.Max(0, b.Flow.Total - b.Local.Height + b.Style.PaddingTop));

    private void PropagateOverflow(int id)
    {
        if (_boxes[id].Inline && (uint)_boxes[id].Owner < _boxes.Length)
        {
            ref readonly var inline = ref _boxes[id];
            if (_boxes[inline.Owner].Flow is not { } rows || (uint)inline.Slot >= rows.Rows.Count ||
                rows.Rows[inline.Slot].Inline is not { } paragraph) return;
            float extra = inline.Measured ? Overflow(inline) : EffectOverflow(inline.Style);
            if (extra <= paragraph.InkOverflow) return;
            paragraph.InkOverflow = extra;
            if (rows is FragmentFlow fragments) RefreshGridRun(fragments, inline.Slot);
            else rows.IncludeOverflow(extra);
            id = inline.Owner;
        }
        for (; id > 0 && id != _documentRoot && _boxes[id].Measured && !_boxes[id].Style.Fixed; id = _boxes[id].Owner)
        {
            ref var b = ref _boxes[id];
            var flow = _boxes[b.Owner].Flow;
            if (flow is IndexedFlow indexed)
            {
                RefreshGridRun(indexed, b.Slot);
                continue;
            }
            float value = Overflow(b);
            if (flow == null || flow.Overhang >= value) return;
            flow.IncludeOverflow(value);
        }
    }

    private void PropagateHeight(int id)
    {
        while (id > 0 && id != _documentRoot)
        {
            ref var box = ref _boxes[id];
            if (box.Style.Fixed || box.Inline) return;
            ref var parent = ref _boxes[box.Owner];
            var flow = parent.Flow;
            if (parent.Dirty || flow == null || box.Slot >= flow.Rows.Count || flow.Rows[box.Slot].Node != id) return;
            flow.SetHeight(box.Slot, BlockHeight(flow, box.Slot, id, ref box));
            PropagateOverflow(id);
            if (SpecifiedBlockHeight(parent)) return;
            var bounds = parent.Local;
            float height = UsedBlockHeight(parent, flow.Total);
            if (bounds.Height == height) return;
            parent.Local = new Rect(bounds.X, bounds.Y, bounds.Width, height);
            id = box.Owner;
        }
    }

    private static bool SpecifiedBlockHeight(in Box box) =>
        box.Style.Height.HasValue || box.Style.HeightFraction.HasValue && !box.IndefiniteHeightBasis;

    private bool IndefiniteBlockBasis(int id, in Box box, GridConstraint constraint)
    {
        // CSS 2.1 §10.5. Available space can pass through an auto-height block, but it
        // cannot serve as the percentage basis of another normal-flow block.
        ref readonly var s = ref box.Style;
        if (!_standardsMode || constraint != GridConstraint.None || box.Owner == _documentRoot || (uint)box.Owner >= _boxes.Length ||
            s.Display is not (BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.InlineBlock or BoxDisplay.Inline or BoxDisplay.Flex or BoxDisplay.Grid) ||
            s.HeightSize.Unit != SizeUnit.Fraction && s.MinHeightSize.Unit != SizeUnit.Fraction && s.MaxHeightSize.Unit != SizeUnit.Fraction ||
            Position(s) is BoxPosition.Absolute or BoxPosition.Fixed || s.Flow?.Columns == true ||
            _dom.Tag(id) is "input" or "textarea" or "select" or "progress" or "meter")
            return false;
        ref readonly var parent = ref _boxes[box.Owner];
        return parent.GridConstraint == GridConstraint.None && parent.Style.Display is BoxDisplay.Block or BoxDisplay.FlowRoot &&
            parent.Style.Flow?.Columns != true && !SpecifiedBlockHeight(parent);
    }

    private static BoxSize BlockLimit(BoxSize limit, bool indefinite) =>
        indefinite && limit.Unit == SizeUnit.Fraction ? default : limit;

    private static float UsedBlockHeight(in Box box, float content)
    {
        ref readonly var style = ref box.Style;
        content = Math.Max(0, content - (box.Flow?.CollapsedAfter ?? 0));
        if (style.HeightSize.Calculated)
        {
            float extra = style.BorderBox ? style.PaddingTop + style.PaddingBottom : 0;
            content = Math.Max(0, style.HeightSize.FromIntrinsic(content + extra) - extra);
        }
        if (!box.IndefiniteHeightBasis) return UsedHeight(style, content, box.AvailableHeight);
        float padding = style.PaddingTop + style.PaddingBottom;
        return padding + ClampSize(content, box.AvailableHeight, BlockLimit(style.MinHeightSize, true),
            BlockLimit(style.MaxHeightSize, true), style.BorderBox ? padding : 0);
    }

    private float? Dimension(int id, string key)
    {
        var token = _dom.Attribute(id, key).AsSpan().Trim();
        if (token.IsEmpty) return null;
        if (key is "width" or "height")
        {
            if (token.EndsWith("px", StringComparison.OrdinalIgnoreCase)) token = token[..^2];
            return float.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out float size)
                && size is >= 0 and <= 1_000_000 ? size : null;
        }
        return int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= 1_000_000 ? n : null;
    }

    private float? SvgPercentage(int id, string key, float basis)
    {
        var token = _dom.Attribute(id, key).AsSpan().Trim();
        return token.EndsWith("%") && float.TryParse(token[..^1], NumberStyles.Float,
            CultureInfo.InvariantCulture, out float percent) && percent is >= 0 and <= 1_000_000
            ? Math.Min(1_000_000, percent / 100 * basis) : null;
    }

    private void Measure(int id, float available, float availableHeight, GridConstraint constraint = GridConstraint.None,
        TextLayout? shaped = null, float? containingWidth = null, Exclusions? exclusions = null, float blockTop = 0,
        GridStyle? subgrid = null)
    {
        ref var box = ref _boxes[id];
        bool indefinite = IndefiniteBlockBasis(id, box, constraint);
        if (subgrid == null && exclusions == null && !_all && box.Measured && !box.Dirty && !box.Wrapped && box.Available == available && box.AvailableHeight == availableHeight &&
            box.GridConstraint == constraint && box.IndefiniteHeightBasis == indefinite && (containingWidth == null || containingWidth == available)) return;
        box.IndefiniteHeightBasis = indefinite;
        box.GridConstraint = constraint;
        _layouts++;
        box.Available = available;
        box.AvailableHeight = availableHeight;
        // The viewport constrains the scaled document. Resolve its root
        // blocks and their percentage descendants in unscaled CSS pixels.
        if ((id == _html || id == _body) && constraint == GridConstraint.None && box.Style.CssZoom is > 0 and not 1)
        {
            available = Math.Min(16_777_216, available / box.Style.CssZoom);
            availableHeight = Math.Min(16_777_216, availableHeight / box.Style.CssZoom);
        }
        if (box.Style.Flow?.Edges is { } edges && constraint is not (GridConstraint.FlexWidth or GridConstraint.FlexSize or GridConstraint.FlexNatural))
            box.Style = edges.Resolve(box.Style, available);
        var s = box.Style;
        box.Measured = true;
        box.Dirty = false;
        float px = s.PaddingLeft + s.PaddingRight, py = s.PaddingTop + s.PaddingBottom;
        float? width = s.WidthSize.Resolve(available), height = BlockLimit(s.HeightSize, indefinite).Resolve(availableHeight);
        if (constraint is GridConstraint.FlexWidth or GridConstraint.FlexSize or GridConstraint.FlexNatural)
            width = Math.Max(0, available - (s.BorderBox ? 0 : px));
        else if (s.WidthSize.Unit is SizeUnit.FitContent or SizeUnit.MinContent or SizeUnit.MaxContent &&
            _dom.Tag(id) is not ("canvas" or "img" or "svg" or "iframe" or "video" or "audio" or "input" or "textarea" or "select" or "progress" or "meter"))
        {
            var (min, max) = IntrinsicChildren(id);
            width = IntrinsicWidth(s.WidthSize.Unit, min, max, available - px - s.MarginLeft - s.MarginRight) + (s.BorderBox ? px : 0);
        }
        if (constraint == GridConstraint.FlexSize) height = Math.Max(0, availableHeight - (s.BorderBox ? 0 : py));
        if (constraint == GridConstraint.FlexNatural || constraint == GridConstraint.Intrinsic && s.HeightFraction.HasValue) height = null;
        if (constraint == GridConstraint.Stretch)
            height = Math.Max(0, availableHeight - s.MarginTop - s.MarginBottom - (s.BorderBox ? 0 : py));
        if (s.Display == BoxDisplay.Table)
        {
            MeasureTable(id, available, availableHeight, width, height);
            return;
        }
        if (box.Flow is TableFlow || box.Flow is FlexFlow && !IsFlex(s.Display) || box.Flow is GridFlow && !IsGrid(s.Display) ||
            box.Flow is FragmentFlow && !box.Complex && s.Flow?.Columns != true) box.Flow = null;
        box.Wrapped = exclusions != null;
        string tag = _dom.Tag(id);
        bool replaced = tag is "canvas" or "img" or "svg" or "iframe" or "video" or "audio";
        bool formControl = tag is "input" or "textarea" or "select" or "progress" or "meter";
        // Grid row contributions are measured after the column width has
        // resolved. This can be the item's only measurement for an auto row.
        bool ratioHeight = s.AspectRatio > 0 && !height.HasValue &&
            constraint is GridConstraint.None or GridConstraint.Area or GridConstraint.Intrinsic or GridConstraint.FlexWidth;
        if (s.AspectRatio > 0 && width == null && height.HasValue && constraint == GridConstraint.None && !replaced)
            width = Math.Min(16_777_216, height.Value * s.AspectRatio);
        if (replaced)
        {
            if (tag != "canvas")
            {
                if (!s.WidthSpecified) width ??= Dimension(id, "width");
                if (!s.HeightSpecified) height ??= Dimension(id, "height");
            }
            if (tag == "svg")
            {
                width ??= SvgPercentage(id, "width", available);
                if (!indefinite) height ??= SvgPercentage(id, "height", availableHeight);
            }
            if (width.HasValue && !height.HasValue && s.Flow != null && tag == "img")
                width = ClampSize(width.Value, containingWidth ?? available, s.MinWidthSize, s.MaxWidthSize, s.BorderBox ? px : 0);
            if (s.AspectRatio > 0)
            {
                if (width == null && height.HasValue) width = Math.Min(16_777_216, height.Value * s.AspectRatio);
                else if (height == null && width.HasValue) height = Math.Min(16_777_216, width.Value / s.AspectRatio);
                else if (height.HasValue) ratioHeight = false;
            }
            MeasureImage(id, ref width, ref height);
        }
        else if (formControl)
        {
            // UA dimensions describe the content. Author-specified lengths already
            // follow box-sizing, including an explicit border-box assignment.
            bool autoWidth = width == null && Dimension(id, "width") == null;
            bool autoHeight = height == null && Dimension(id, "height") == null;
            MeasureControl(id, s, ref width, ref height);
            if (autoWidth && s.BorderBox) width += px;
            if (autoHeight && s.BorderBox) height += py;
        }
        float inner = Math.Max(0, width.HasValue ? width.Value - (s.BorderBox ? px : 0) : available - px - s.MarginLeft - s.MarginRight);
        if (s.WidthSize.Calculated && constraint is not (GridConstraint.FlexWidth or GridConstraint.FlexSize or GridConstraint.FlexNatural))
        {
            float extra = s.BorderBox ? px : 0;
            width = s.WidthSize.FromIntrinsic(inner + extra);
            inner = Math.Max(0, width.Value - extra);
        }
        // Natural blocks resolve the calculation once their children have
        // been laid out. Controls, images and ratio boxes already have a basis.
        if (height.HasValue && s.HeightSize.Calculated && !ratioHeight &&
            constraint is not (GridConstraint.FlexSize or GridConstraint.Stretch))
            height = s.HeightSize.FromIntrinsic(height.Value);
        // A non-stretched row item has no definite height for percentage descendants.
        float childHeight = Math.Max(0, height.HasValue ? height.Value - (s.BorderBox ? py : 0) :
            constraint == GridConstraint.FlexWidth ? 0 : availableHeight);
        if (s.Flow != null && constraint is not (GridConstraint.FlexWidth or GridConstraint.FlexNatural or GridConstraint.FlexSize))
            inner = ClampSize(inner, containingWidth ?? available, s.MinWidthSize, s.MaxWidthSize, s.BorderBox ? px : 0);
        if (tag == "fieldset" && s.MinWidthSize.Unit == SizeUnit.MinContent)
            inner = Math.Max(inner, IntrinsicChildren(id).Min);
        // Use the constrained width, including stretch and percentage widths.
        // For a specified ratio the reference box follows box-sizing.
        if (ratioHeight && (width.HasValue || s.Display is BoxDisplay.Block or BoxDisplay.FlowRoot or BoxDisplay.Flex or BoxDisplay.Grid))
        {
            float ratioWidth = inner + (s.BorderBox ? px : 0);
            height = s.HeightSize.FromIntrinsic(Math.Min(16_777_216, ratioWidth / s.AspectRatio));
            childHeight = Math.Max(0, height.Value - (s.BorderBox ? py : 0));
        }
        if (s.Flow != null && height.HasValue && constraint != GridConstraint.FlexSize)
            childHeight = ClampSize(childHeight, availableHeight, BlockLimit(s.MinHeightSize, indefinite),
                BlockLimit(s.MaxHeightSize, indefinite), s.BorderBox ? py : 0);
        float left = s.MarginLeft;
        if (constraint == GridConstraint.None && (s.AutoMargins & AutoMargin.Left) != 0 && !Floating(s) && Position(s) is not (BoxPosition.Fixed or BoxPosition.Absolute))
            left = Math.Max(0, available - inner - px - s.MarginRight) / ((s.AutoMargins & AutoMargin.Right) != 0 ? 2 : 1);
        box.DeferredExtent = 0;
        if (s.Ruby && _flowDepth < 32)
        {
            _flowDepth++;
            try
            {
                var size = MeasureRuby(id, childHeight);
                box.Local = new Rect(left, s.MarginTop, (width.HasValue ? inner : size.Width) + px,
                    (height.HasValue ? childHeight : size.Height) + py);
            }
            finally { _flowDepth--; }
            return;
        }
        if (formControl)
        {
            box.Flow = null;
            box.Local = new Rect(left, s.MarginTop, inner + px, childHeight + py);
            if (tag == "textarea" || tag == "input" && InputType(id) is not ("button" or "submit" or "reset" or "checkbox" or "radio" or "range" or "file" or "color"))
                _ = CreateControlText(id);
            return;
        }
        if (!replaced && (IsGrid(s.Display) || IsFlex(s.Display)))
        {
            float content = IsFlex(s.Display)
                ? MeasureFlex(id, ref inner, height.HasValue ? childHeight : null, availableHeight)
                : MeasureGrid(id, ref inner, height.HasValue ? childHeight : null, availableHeight, subgrid);
            box.Local = new Rect(left, s.MarginTop,
                inner + px, height.HasValue ? childHeight + py : UsedBlockHeight(box, content));
            return;
        }
        int leaf = _dom.FlatFirst(id);
        // A definite-height block with exactly one text node has no element descendants
        // whose geometry depends on shaping. Account for potential overflow even when offscreen.
        bool hasContent = !replaced && (leaf >= 0 || box.GeneratedText != 0 || HasFlowPseudo(id));
        if (hasContent && !_forceEager && height.HasValue && exclusions == null &&
            s.Options?.Get("content-visibility") == "auto" && s.Display is BoxDisplay.Block or BoxDisplay.FlowRoot)
        {
            // A definite block size lets the outer flow reserve the exact space.
            // Materialize the contents on approach or when a descendant needs geometry.
            _hasDeferred = _hasDeferredSubtrees = _refreshVisible = true;
            box.Flow = null;
            box.DeferredExtent = Math.Max(1, childHeight + py);
        }
        else if (hasContent && exclusions != null)
        {
            // Keep edges in the formatting root's coordinates. Ordinary blocks
            // only change the line interval while their children are measured.
            var saved = (exclusions.X, exclusions.Y, exclusions.Width);
            exclusions.X += left + s.PaddingLeft;
            exclusions.Y += blockTop + s.MarginTop + s.PaddingTop;
            exclusions.Width = inner;
            try { BuildFragments(id, inner, childHeight, height.HasValue, exclusions); }
            finally { (exclusions.X, exclusions.Y, exclusions.Width) = saved; }
        }
        else if (hasContent && (box.Complex || s.Flow?.Columns == true))
            BuildFragments(id, inner, childHeight, height.HasValue);
        else if (shaped != null && box.GeneratedText == 0 && !CascadeAt(id).HasPseudo(CssCascade.PseudoTarget.FirstLetter))
        {
            shaped.Layout(inner);
            var flow = box.Flow ??= new FlowIndex();
            flow.Reset();
            var paragraph = SingleText(id, leaf, 0, shaped, inner, childHeight);
            flow.Rows.Add(new() { Node = leaf, Inline = paragraph, Height = paragraph.Height });
            flow.Seal();
        }
        else if (!replaced && !_forceEager && height.HasValue && box.GeneratedText == 0 && (!box.Inline || s.Clip) &&
            leaf >= 0 && _dom.FlatNext(leaf) < 0 &&
            _dom.Tag(leaf) == "#text" && (s.Clip || _dom.TextContent(leaf).Length <= 128))
        {
            _hasDeferred = _refreshVisible = true;
            box.Flow = null;
            box.DeferredExtent = s.Clip ? Math.Max(1, childHeight + py) :
                1 + s.PaddingTop + (1 + _dom.TextContent(leaf).Length) * Math.Max(s.LineHeight, s.FontSize * 2);
        }
        else if (hasContent) BuildRows(id, inner, childHeight);
        else box.Flow = null;
        float h = height.HasValue ? childHeight : box.Flow?.Total ?? 0;
        if (!height.HasValue && tag == "li" && s.Marker != MarkerType.None) h = Math.Max(h, s.LineHeight);
        box.Local = new Rect(left, s.MarginTop, inner + px, height.HasValue ? h + py : UsedBlockHeight(box, h));
    }

    private bool _forceEager, _hasDeferredSubtrees;
    private readonly HashSet<int> _realized = [];
    private readonly List<int> _evicted = [];

    private void RealizeAncestors(int id)
    {
        if (!_hasDeferredSubtrees || id <= 0 || (uint)id >= _boxes.Length || !InViewportTree(id)) return;
        List<int>? skipped = null;
        for (int n = _dom.FlatParent(id); n > 0 && n != _documentRoot; n = _dom.FlatParent(n))
        {
            ref readonly var b = ref _boxes[n];
            if (b.Style.Display == BoxDisplay.None) return;
            if (b.DeferredExtent > 0 && b.Flow == null && b.Style.Options?.Get("content-visibility") == "auto")
                (skipped ??= []).Add(n);
        }
        if (skipped == null) return;
        for (int i = skipped.Count - 1; i >= 0; --i) RealizeContent(skipped[i]);
    }

    private void RealizeContent(int id)
    {
        ref var box = ref _boxes[id];
        if (box.Flow != null || box.DeferredExtent <= 0) return;
        var s = box.Style;
        BuildRows(id, Math.Max(0, box.Local.Width - s.PaddingLeft - s.PaddingRight),
            Math.Max(0, box.Local.Height - s.PaddingTop - s.PaddingBottom));
        _realized.Add(id);
    }

    private void RevealViewport()
    {
        _viewportRevision++;
        SampleTimelines();
        _refreshVisible = false;
        if (!_hasDeferred) return;
        long started = System.Diagnostics.Stopwatch.GetTimestamp();
        try { RevealViewportCore(); }
        finally { RevealTicks += System.Diagnostics.Stopwatch.GetTimestamp() - started; }
    }

    private void RevealViewportCore()
    {
        _visibleMarkers.Clear();
        // Keep recently visible fixed-height text for reverse scrolling, but don't grow
        // the retained list to the size of the document as the user scrolls to the end.
        if (_realized.Count > 256)
        {
            _evicted.Clear();
            foreach (int id in _realized)
            {
                ref var box = ref _boxes[id];
                if (box.DeferredExtent <= 0 || !InViewportTree(id)) { _evicted.Add(id); continue; }
                var bounds = Bounds(id);
                if (bounds.Y < _viewport.Height * 3 && bounds.Bottom + box.DeferredExtent > -2 * _viewport.Height) continue;
                var ink = VisualBounds(id, new Rect(bounds.X, bounds.Y, bounds.Width, Math.Max(bounds.Height, box.DeferredExtent)));
                if (ink.Intersects(Screen)) continue;
                box.Flow = null;
                _evicted.Add(id);
            }
            foreach (int id in _evicted) _realized.Remove(id);
        }
        Reveal(_documentRoot, -ScrollY, Screen);
        foreach (int id in _fixed)
            if (InViewportTree(id)) Reveal(id, 0, Screen);
    }

    private void Reveal(int id, float y, Rect clip)
    {
        ref var box = ref _boxes[id];
        ref readonly var s = ref box.Style;
        if (s.Display == BoxDisplay.None) return;
        if (s.MatrixRequired)
        {
            if (!TryInverse(LocalMatrix(id, Bounds(id)), out var inverse)) return;
            clip = clip.TransformBounds(inverse);
            if (!clip.IsFinite) return;
        }
        if (s.Filter != null) clip = FilterInput(s.Filter, clip);
        if (s.TextShadow.Enabled) clip = clip.Inflate(Math.Abs(s.TextShadow.Y) + s.TextShadow.Outset);
        y += box.Local.Y + s.TranslateY + s.TranslateYFraction * box.Local.Height;
        if (s.Clip && (y > clip.Bottom || y + box.Local.Height < clip.Top)) return;
        if (_dom.Tag(id) == "details" && y <= clip.Bottom && y + s.PaddingTop >= clip.Top && _dom.HasDefaultSummary(id))
            PrepareDisclosure(id, s);
        if ((_dom.Tag(id) == "li" || _dom.IsPrimarySummary(id)) &&
            (s.Marker != MarkerType.None || CascadeAt(id).HasPseudo(CssCascade.PseudoTarget.Marker)) && s.Display == BoxDisplay.Block &&
            y <= clip.Bottom && y + Math.Max(box.Local.Height, s.LineHeight) >= clip.Top) PrepareMarker(id, box);
        if (box.DeferredExtent > 0)
        {
            if (y > clip.Bottom + s.FontSize || y + Math.Max(box.Local.Height, box.DeferredExtent) < clip.Top) return;
            RealizeContent(id);
            if (s.Options?.Get("content-visibility") != "auto") return;
        }
        if (box.Flow is not { } flow) return;
        y += s.PaddingTop + flow.ContentOffset - ScrollOffset(id);
        foreach (var (i, offset) in flow.Visible(clip.Top - y, clip.Bottom - y))
        {
            var row = flow.Rows[i];
            if (row.Inline == null) Reveal(row.Node, y + offset + StickyShift(row.Node, flow, 0, y).Y, clip);
            else foreach (int obj in row.Inline.Objects) Reveal(obj, y + offset, clip);
        }
    }

    private void BuildRows(int id, float width, float height)
    {
        if (_boxes[id].Complex || _boxes[id].Style.Flow?.Columns == true)
        {
            BuildFragments(id, width, height, SpecifiedBlockHeight(_boxes[id]));
            return;
        }
        var flow = _boxes[id].Flow ??= new FlowIndex();
        flow.Reset();
        byte generated = _boxes[id].GeneratedText;
        bool ordered = _dom.Tag(id) == "ol";
        bool reversed = ordered && _dom.Attribute(id, "reversed") != null;
        int ordinal = ordered ? FirstOrdinal(id, reversed) : 1;
        for (int child = NextFormattingItem(id, -1); child >= 0;)
        {
            ref var b = ref _boxes[child];
            var next = NextFormattingItem(id, child);
            if (b.Style.Display == BoxDisplay.None) { child = next; continue; }
            if ((generated & 1) != 0 && b.Style.Display >= BoxDisplay.Block &&
                Position(b.Style) is not (BoxPosition.Absolute or BoxPosition.Fixed))
            {
                AddInline(-1, -1, 1);
                generated &= 2;
            }
            b.Owner = id;
            b.Slot = flow.Rows.Count;
            if (b.Style.Fixed)
            {
                b.Inline = false;
                MeasureFixed(child);
            }
            else if (Position(b.Style) == BoxPosition.Absolute)
            {
                // Its containing block places it once the in-flow height is known.
                b.Inline = false;
            }
            else if (b.Style.Display >= BoxDisplay.Block)
            {
                b.Inline = false;
                AssignOrdinal(child, ordered, reversed, ref ordinal);
                Measure(child, width, height);
                flow.IncludeOverflow(Overflow(b));
                flow.Rows.Add(new() { Node = child, Height = BlockHeight(flow, b.Slot, child, ref b) });
            }
            else
            {
                int end = next;
                // Comments, scripts and display:none do not interrupt an inline formatting context.
                while (end >= 0 && (_boxes[end].Style.Display == BoxDisplay.None ||
                    (!_boxes[end].Style.Fixed && _boxes[end].Style.Display < BoxDisplay.Block)))
                    end = NextFormattingItem(id, end);
                AddInline(child, end, end < 0 ? generated : (byte)(generated & 1));
                generated = end < 0 ? (byte)0 : (byte)(generated & 2);
                next = end;
            }
            child = next;
        }
        if (generated != 0) AddInline(-1, -1, generated);
        flow.Seal();
        if (_dom.Tag(id) == "details") CollapseDetailsMargin(id, flow);

        void AddInline(int first, int end, byte ownerText)
        {
            var paragraph = BuildInline(id, first, end, width, height, flow.Rows.Count, ownerText);
            if (paragraph != null)
                flow.Rows.Add(new() { Node = first < 0 ? id : first, Height = paragraph.Height, Inline = paragraph });
        }
    }

    private static readonly string[] Monospace = ["monospace"], Serif = ["serif"], SansSerif = ["sans-serif"], SystemUi = ["system-ui"];
    private static readonly string[] Arial = ["Arial"], Georgia = ["Georgia"], Tahoma = ["Tahoma"],
        TimesNewRoman = ["Times New Roman"], Verdana = ["Verdana"], CourierNew = ["Courier New"];

    private static string[] FontFamilies(FontFamilyList? list, GenericFamily family) =>
        list?.Names ?? family switch
        {
            GenericFamily.Monospace => Monospace, GenericFamily.Serif => Serif, GenericFamily.SansSerif => SansSerif,
            GenericFamily.System => SystemUi, GenericFamily.Arial => Arial, GenericFamily.Georgia => Georgia,
            GenericFamily.Tahoma => Tahoma, GenericFamily.TimesNewRoman => TimesNewRoman, GenericFamily.Verdana => Verdana,
            GenericFamily.CourierNew => CourierNew, _ => Array.Empty<string>()
        };

    private float CapRatio(FontFamilyList? list, GenericFamily family, int weight, FontStyle style)
    {
        var families = FontFamilies(list, family);
        var query = new FontQuery(families.Length == 0 ? _text.DefaultFontFamilies : families,
            new FontWeight(Math.Clamp(weight, 1, 1000)), style);
        var metrics = _text.Fonts.Match(query)?.Metrics ?? default;
        int height = metrics.CapHeight > 0 ? metrics.CapHeight : metrics.Ascender;
        return height > 0 && metrics.UnitsPerEm > 0 ? height * metrics.GetScale(1) : .7f;
    }

    private TextStyle Font(in BoxStyle s, float baselineShift = 0)
    {
        var families = FontFamilies(s.FontList, s.Family);
        var weight = new FontWeight(Math.Clamp(s.FontWeight, 1, 1000));
        var faceStyle = s.FontStyle;
        if (s.Visual?.Get("font-synthesis") is { } synthesis)
        {
            var query = new FontQuery(families.Length == 0 ? _text.DefaultFontFamilies : families, weight, faceStyle);
            if (_text.Fonts.Match(query) is { } face)
            {
                if (!synthesis.Contains("weight", StringComparison.Ordinal) && weight.Value >= 600 && face.Descriptor.Weight.Value < 600)
                    weight = face.Descriptor.Weight;
                if (!synthesis.Contains("style", StringComparison.Ordinal) && face.Descriptor.Style == FontStyle.Normal)
                    faceStyle = FontStyle.Normal;
            }
        }
        float size = s.FontSize;
        if (s.Visual is { FontAdjust: >= 0 } visual)
        {
            var query = new FontQuery(families.Length == 0 ? _text.DefaultFontFamilies : families, weight, s.FontStyle);
            var metrics = _text.Fonts.Match(query)?.Metrics ?? default;
            float ratio = metrics.XHeight * metrics.GetScale(1);
            size = Math.Clamp(size * visual.FontAdjust / (ratio > 0 ? ratio : .5f), .01f, 16_777_216);
        }
        return new()
        {
            FontFamilies = families, FontSize = size, LineHeight = LineHeight.Pixels(s.LineHeight),
            LetterSpacing = s.LetterSpacing, WordSpacing = s.WordSpacing, BaselineShift = baselineShift,
            FontWeight = weight, FontStyle = faceStyle,
            TextTransform = s.Visual?.Casing ?? TextTransform.None,
            Features = s.Visual?.Features, Variation = s.Visual?.Axes ?? default
        };
    }

    private static bool SameFont(in BoxStyle a, in BoxStyle b) => a.Family == b.Family && a.FontStyle == b.FontStyle &&
        a.LetterSpacing == b.LetterSpacing && a.WordSpacing == b.WordSpacing && Equals(a.Visual, b.Visual) &&
        a.FontWeight == b.FontWeight && a.FontList == b.FontList && a.FontSize == b.FontSize && a.LineHeight == b.LineHeight;

    private ParagraphStyle? _lastFormat;
    private BoxStyle _lastStyle;

    // Only clipped inline overflow takes a marker. It does not impose a line
    // limit, and changing overflow alone must invalidate the shaped paragraph.
    private static bool UsesEllipsis(in BoxStyle style) =>
        style.Visual is { MaxLines: > 0 } || style.OverflowX != OverflowMode.Visible && style.Visual is { Ellipsis: true };

    private static bool SameParagraph(in BoxStyle a, in BoxStyle b) =>
        a.WhiteSpace == b.WhiteSpace && a.Align == b.Align && a.WordBreak == b.WordBreak &&
        a.OverflowWrap == b.OverflowWrap && a.TextIndent == b.TextIndent &&
        UsesEllipsis(a) == UsesEllipsis(b) && SameFont(a, b);

    private ParagraphStyle Formatting(in BoxStyle style)
    {
        if (_lastFormat != null && SameParagraph(style, _lastStyle)) return _lastFormat;
        _lastStyle = style;
        return _lastFormat = new ParagraphStyle
        {
            TextStyle = Font(style), LineHeight = LineHeight.Pixels(style.LineHeight),
            WhiteSpace = style.Visual?.Get("text-wrap") == "nowrap" ? WhiteSpace.NoWrap : style.WhiteSpace, TextAlign = style.Align,
            MaxLines = style.Visual?.MaxLines ?? 0, Ellipsis = UsesEllipsis(style) ? ParagraphStyle.HorizontalEllipsis : null,
            TabSize = style.Visual?.TabSize ?? 8, TabSizeIsLength = style.Visual?.LengthTabs == true,
            HangingIndent = style.Visual?.Hanging == true, IndentEachLine = style.Visual?.EachLine == true,
            TextWrapStyle = style.Visual?.Wrap ?? TextWrapStyle.Auto,
            WordBreak = style.WordBreak switch
            {
                CssWordBreak.BreakAll => WordBreak.BreakAll, CssWordBreak.KeepAll or CssWordBreak.AutoPhrase => WordBreak.KeepAll, _ => WordBreak.Normal
            },
            // Legacy word-break: break-word forces anywhere without changing the computed overflow-wrap.
            OverflowWrap = style.WordBreak == CssWordBreak.BreakWord ? OverflowWrap.Anywhere :
                style.OverflowWrap == OverflowWrap.Normal && style.Visual?.Get("hyphens") == "auto" ? OverflowWrap.BreakWord : style.OverflowWrap,
            TextIndent = style.TextIndent.Unit == SizeUnit.Pixels ? style.TextIndent.Value : style.TextIndent.Offset,
            TextIndentPercent = style.TextIndent.Unit == SizeUnit.Fraction ? style.TextIndent.Value : 0
        };
    }

    // AwAUI takes the maximum ascent and descent of every shaped run. For
    // fallback faces these maxima can belong to two different fonts. Keep
    // the full line-height on the paragraph strut and let unshifted glyphs of
    // the same style use that baseline without adding another line box.
    private TextStyle? _runFont, _runBasis;
    private TextStyle GlyphFont(in BoxStyle style, ParagraphStyle paragraph)
    {
        if (_runFont != null && ReferenceEquals(_runBasis, paragraph.TextStyle)) return _runFont;
        _runBasis = paragraph.TextStyle;
        return _runFont = Font(style with { LineHeight = 0 });
    }

    private TextLayout LayoutText(string text, in BoxStyle style, float width)
    {
        var formatting = Formatting(style);
        var builder = _builder;
        if (builder == null) builder = _text.CreateParagraphBuilder(formatting);
        else builder.Reset(formatting);
        if (!System.Text.Ascii.IsValid(text)) builder.PushStyle(GlyphFont(style, formatting));
        builder.AddText(text);
        var layout = builder.Build();
        builder.Reset(formatting);
        _builder = builder;
        layout.Layout(width);
        return layout;
    }

    private static bool OnlyCollapsible(string text, WhiteSpace space) => space switch
    {
        WhiteSpace.Normal or WhiteSpace.NoWrap => text.AsSpan().Trim(" \t\r\n\f").IsEmpty,
        WhiteSpace.PreLine => text.AsSpan().Trim(" \t").IsEmpty,
        _ => text.Length == 0
    };

    private readonly List<Rect> _selection = [];
    private sealed record TextProbe(string Text, BoxStyle Style, TextLayout Layout);
    private readonly Dictionary<int, TextProbe> _probes = [];

    private Paragraph? BuildInline(int owner, int first, int end, float width, float height, int slot, byte ownerText)
    {
        ref readonly var root = ref _boxes[owner].Style;
        if (ownerText == 0 && _dom.FlatParent(first) == owner && NextFormattingItem(owner, first) == end && _dom.Tag(first) == "#text" &&
            root.Visual is not { InitialLetter: > 1 } && (slot != 0 || !CascadeAt(owner).HasPseudo(CssCascade.PseudoTarget.FirstLetter)))
        {
            string text = _dom.TextContent(first);
            if (OnlyCollapsible(text, root.WhiteSpace)) return null;
            if (_probes.TryGetValue(first, out var probe) && probe.Text == text && SameParagraph(probe.Style, root))
            {
                probe.Layout.Layout(width);
                return SingleText(owner, first, slot, probe.Layout, width, height);
            }
            _paragraphs++;
            var line = LayoutText(text, root, width);
            if (text.Length <= 2048 && _probes.Count < 256) _probes[first] = new(text, root, line);
            return SingleText(owner, first, slot, line, width, height);
        }
        return BuildRuns(owner, first, end, width, height, slot, ownerText: ownerText);
    }

    private Paragraph SingleText(int owner, int first, int slot, TextLayout line, float width = 0, float height = 0)
    {
        if (_boxes[owner].Style.OverflowY >= OverflowMode.Auto)
            ReserveScrollBarForText(owner, line, ref width, height);
        ref var leaf = ref _boxes[first];
        leaf.Owner = owner;
        leaf.Slot = slot;
        leaf.Inline = true;
        leaf.Local = new Rect(line.LineCount == 1 ? line.GetLine(0).Left : 0, 0, line.Width, line.Height);
        var paragraph = new Paragraph(line, [first], [], [], [], []) { InkOverflow = EffectOverflow(leaf.Style) };
        ArrangeText(paragraph, _boxes[owner].Style, width, height);
        return paragraph;
    }

    // Scratch belongs to the current formatting invocation, never to the resulting
    // paragraph. Nested inline blocks borrow a different instance. Retain one small
    // buffer per document; release oversized runs instead of pinning their arrays.
    private sealed class RunScratch
    {
        public readonly List<int> Owners = [], Breaks = [], Labels = [], Objects = [];
        public readonly List<Paragraph.TextRun> Runs = [];
        public readonly List<(int Node, int Start, int End, float Shift, int Edges)> Ranges = [];
        public List<LineFragment>? Edges;
        public readonly List<InlineFragment> Fragments = [];
        public void Clear()
        {
            Owners.Clear(); Breaks.Clear(); Labels.Clear(); Objects.Clear();
            Runs.Clear(); Ranges.Clear(); Fragments.Clear(); Edges?.Clear();
        }
    }
    private RunScratch? _runScratch;
    private ParagraphBuilder? _builder;

    private static PlaceholderAlignment InlineAlignment(CellAlign alignment) => alignment switch
    {
        CellAlign.Middle => PlaceholderAlignment.Middle, CellAlign.Top => PlaceholderAlignment.Top,
        CellAlign.Bottom => PlaceholderAlignment.Bottom, CellAlign.TextTop => PlaceholderAlignment.TextTop,
        CellAlign.TextBottom => PlaceholderAlignment.TextBottom, _ => PlaceholderAlignment.Baseline
    };

    private float InlineShift(in BoxStyle style, in BoxStyle parent, bool placeholder = false)
    {
        // Match the conventional UA offsets against the parent em. Positive values raise the baseline.
        switch (style.Vertical)
        {
            case CellAlign.Sub: return -(parent.FontSize / 5 + 1);
            case CellAlign.Super: return parent.FontSize / 3 + 1;
            case CellAlign.Length: return style.VerticalOffset.Resolve(style.LineHeight) ?? 0;
            case CellAlign.Baseline: return 0;
        }
        if (placeholder) return 0; // the formatter aligns atomic boxes against the actual line
        var (above, below, _) = InlineMetrics(style);
        var (parentAbove, parentBelow, xHeight) = InlineMetrics(parent);
        float leading = (style.LineHeight - above - below) / 2;
        float parentLeading = (parent.LineHeight - parentAbove - parentBelow) / 2;
        return style.Vertical switch
        {
            CellAlign.Middle => (xHeight - above + below) / 2,
            CellAlign.TextTop => parentAbove - above - leading,
            CellAlign.TextBottom => below + leading - parentBelow,
            CellAlign.Top => parentAbove + parentLeading - above - leading,
            CellAlign.Bottom => below + leading - parentBelow - parentLeading,
            _ => 0
        };
    }

    private BoxStyle _metricStyle;
    private (float Above, float Below, float XHeight) _inlineMetrics;
    private (float Above, float Below, float XHeight) InlineMetrics(in BoxStyle s)
    {
        if (_inlineMetrics.Above > 0 && SameFont(_metricStyle, s)) return _inlineMetrics;
        var font = Font(s);
        var names = font.FontFamilies.Count == 0 ? _text.DefaultFontFamilies : font.FontFamilies;
        var metrics = _text.Fonts.Match(new FontQuery(names, font.FontWeight, font.FontStyle))?.Metrics ?? default;
        float scale = metrics.GetScale(font.FontSize);
        _metricStyle = s;
        if (scale == 0) return _inlineMetrics = (.8f * font.FontSize, .2f * font.FontSize, .5f * font.FontSize);
        // Snap ascent and descent independently to the device grid. Leading
        // belongs to the line box, not to the inline element's border box.
        float pixelScale = Dpr > 0 ? Dpr : 1;
        return _inlineMetrics = (MathF.Round(metrics.Ascender * scale * pixelScale) / pixelScale,
            MathF.Round(-metrics.Descender * scale * pixelScale) / pixelScale,
            metrics.XHeight > 0 ? metrics.XHeight * scale : .5f * font.FontSize);
    }

    private Paragraph? BuildRuns(int owner, int first, int end, float width, float height, int slot, BoxStyle? runStyle = null, byte ownerText = 0)
    {
        var root = runStyle ?? _boxes[owner].Style;
        WhiteSpace? mode = null;
        CssWordBreak? wordBreak = null;
        OverflowWrap? overflowWrap = null;
        bool mixed = false, afterSpace = true;
        for (int i = first; i >= 0 && i != end && !mixed; i = NextFormattingItem(owner, i)) CollectMode(i);
        // AwAUI has a paragraph-wide white-space setting. Hand it the original, unmodified runs
        // for uniform paragraphs; only mixed paragraphs need local collapse before shaping.
        var space = !mixed ? mode ?? root.WhiteSpace :
            root.WhiteSpace is WhiteSpace.Pre or WhiteSpace.NoWrap ? WhiteSpace.Pre : WhiteSpace.PreWrap;
        var formatting = Formatting(root with
        {
            WhiteSpace = space, WordBreak = mixed ? root.WordBreak : wordBreak ?? root.WordBreak,
            OverflowWrap = mixed ? root.OverflowWrap : overflowWrap ?? root.OverflowWrap
        });
        var builder = _builder;
        _builder = null; // measuring an inline-block may recursively build another paragraph
        if (builder == null) builder = _text.CreateParagraphBuilder(formatting);
        else builder.Reset(formatting);
        var scratch = _runScratch ?? new RunScratch();
        _runScratch = null;
        var owners = scratch.Owners;
        var breaks = scratch.Breaks;
        var labels = scratch.Labels;
        var objects = scratch.Objects;
        var runs = scratch.Runs;
        var ranges = scratch.Ranges;
        Dictionary<int, (Color Ink, bool Hidden, BoxShadow Shadow)>? generated = null;
        List<Paragraph.InlinePseudo>? inlinePseudos = null;
        Paragraph.InitialSpan? initialSpan = null;
        bool tryInitial = slot == 0 && !mixed && CascadeAt(owner).HasPseudo(CssCascade.PseudoTarget.FirstLetter);
        float inkOverflow = 0;
        int offset = 0;
        int edgeDepth = 0;
        bool content = false;
        if ((ownerText & 1) != 0) AppendGenerated(owner, true, 0);
        for (int i = first; i >= 0 && i != end; i = NextFormattingItem(owner, i)) AppendInline(i, owner, 0);
        if ((ownerText & 2) != 0) AppendGenerated(owner, false, 0);
        if (!content && objects.Count == 0)
        {
            ReleaseScratch();
            return null;
        }
        _paragraphs++;
        var fragments = scratch.Fragments;
        var layout = builder.Build();
        layout.Layout(width);
        if (root.OverflowY >= OverflowMode.Auto && runStyle == null)
            ReserveScrollBarForText(owner, layout, ref width, height);
        foreach (var (node, start, finish, shift, edges) in ranges)
        {
            if (edges >= 0)
            {
                var parts = scratch.Edges ??= [];
                parts.Clear();
                layout.GetInlineBoxFragments(edges, parts);
                ref readonly var style = ref _boxes[node].Style;
                Rect union = default;
                foreach (var part in parts)
                {
                    float left = part.Left + ((part.IsRightToLeft ? part.IsEnd : part.IsStart) ? style.MarginLeft : 0);
                    float right = part.Right - ((part.IsRightToLeft ? part.IsStart : part.IsEnd) ? style.MarginRight : 0);
                    var bounds = Rect.FromLTRB(left, part.ContentTop - style.PaddingTop, Math.Max(left, right), part.ContentBottom + style.PaddingBottom);
                    union = union.Union(bounds);
                    fragments.Add(new(node, bounds, part.Baseline));
                    inkOverflow = Math.Max(inkOverflow, Math.Max(part.LineTop - bounds.Top, bounds.Bottom - part.LineBottom));
                }
                _boxes[node].Local = union;
                continue;
            }
            _selection.Clear();
            layout.GetSelectionRects(new TextRange(start, finish), _selection);
            Rect r = default;
            bool element = _dom.Tag(node) != "#text";
            ref readonly var span = ref _boxes[node].Style;
            bool inline = element && span.Display == BoxDisplay.Inline && !span.RubyText;
            var metrics = inline ? InlineMetrics(span) : default;
            int line = 0;
            foreach (var part in _selection)
            {
                if (!element) { r = r.Union(part); continue; }
                while (line + 1 < layout.LineCount && layout.GetLine(line + 1).Top <= part.Top) line++;
                float baseline = layout.GetLine(line).Baseline - shift;
                // Selection rectangles span the entire line, including leading
                // and tall siblings. Inline borders surround the font box.
                var bounds = inline ? new Rect(part.X, baseline - metrics.Above - span.PaddingTop, part.Width,
                    metrics.Above + metrics.Below + span.PaddingTop + span.PaddingBottom) : part;
                r = r.Union(bounds);
                fragments.Add(new(node, bounds, baseline));
                inkOverflow = Math.Max(inkOverflow, Math.Max(part.Top - bounds.Top, bounds.Bottom - part.Bottom));
            }
            _boxes[node].Local = r;
        }
        int pseudoCount = 0;
        for (int i = 0; i < objects.Count; ++i)
        {
            ref var item = ref _boxes[objects[i]];
            // The formatter advances by the margin box. Painting and hit
            // testing use the border box, including when a margin is negative.
            // Generated placeholders have no DOM id in the object array.
            while (inlinePseudos != null && pseudoCount < inlinePseudos.Count &&
                inlinePseudos[pseudoCount].Slot == i + pseudoCount) pseudoCount++;
            var outer = layout.GetPlaceholderRect(i + pseudoCount);
            item.Local = new Rect(outer.X + item.Style.MarginLeft, outer.Y + item.Style.MarginTop,
                item.Local.Width, item.Local.Height);
            inkOverflow = Math.Max(inkOverflow, Overflow(item));
        }
        var result = new Paragraph(layout, owners.ToArray(), breaks.ToArray(), labels.ToArray(), objects.ToArray(), fragments.ToArray())
        {
            Generated = generated,
            InlinePseudos = inlinePseudos,
            Initial = initialSpan,
            InkOverflow = inkOverflow,
            Runs = runs.Count == 0 || runs.Count == 1 && runs[0].Start == 0 && runs[0].DomOffsets == null && objects.Count == 0
                ? null : runs.ToArray()
        };
        ArrangeText(result, root, width, height);
        ReleaseScratch();
        return result;

        void ReleaseScratch()
        {
            if (offset > 4096 || owners.Count > 256 || ranges.Count > 512 || scratch.Fragments.Count > 1024) return;
            scratch.Clear();
            _runScratch = scratch;
            _builder = builder;
        }

        void CollectMode(int node)
        {
            ref readonly var style = ref _boxes[node].Style;
            if (style.Display == BoxDisplay.None) return;
            if (_dom.Tag(node) == "#text" || _boxes[node].GeneratedText != 0)
            {
                mode ??= style.WhiteSpace;
                mixed = mode != style.WhiteSpace;
                wordBreak ??= style.WordBreak;
                overflowWrap ??= style.OverflowWrap;
                if (wordBreak != style.WordBreak) wordBreak = root.WordBreak;
                if (overflowWrap != style.OverflowWrap) overflowWrap = root.OverflowWrap;
            }
            else if (style.Display is BoxDisplay.Inline or BoxDisplay.Contents)
                for (int c = _dom.FlatFirst(node); c >= 0 && !mixed; c = _dom.FlatNext(c)) CollectMode(c);
        }

        void AppendInline(int node, int parent, float shift)
        {
            ref var b = ref _boxes[node];
            if (b.Style.Display == BoxDisplay.None) return;
            b.Owner = owner;
            b.Slot = slot;
            b.Inline = true;
            int start = offset;
            var tag = _dom.Tag(node);
            // Inline wrappers (including custom elements with shadow trees)
            // may contain an independent block formatting context. Flattening
            // its descendants into this paragraph loses flex/grid placement,
            // scroll ports and explicit sizes.
            bool nestedBlock = b.Style.Display is BoxDisplay.Block or BoxDisplay.Flex or BoxDisplay.Grid or BoxDisplay.FlowRoot or BoxDisplay.Table
                && Position(b.Style) is not (BoxPosition.Absolute or BoxPosition.Fixed);
            if (nestedBlock || tag is "img" or "canvas" or "svg" or "iframe" or "video" || b.Style.Display is BoxDisplay.InlineBlock or BoxDisplay.InlineGrid or BoxDisplay.InlineFlex)
            {
                // Auto-sized atomic inline formatting contexts shrink to their
                // intrinsic range before they enter the surrounding paragraph.
                // Measuring against the whole line width makes float-only
                // inline-blocks expand to a full row and defeats centering.
                float objectWidth = b.Style.Display is BoxDisplay.InlineBlock or BoxDisplay.InlineGrid or BoxDisplay.InlineFlex
                    ? ShrinkToFit(node, width) : width;
                Measure(node, objectWidth, height);
                var alignment = nestedBlock ? PlaceholderAlignment.Top : InlineAlignment(b.Style.Vertical);
                shift += InlineShift(b.Style, _boxes[parent].Style, placeholder: true);
                float baseline = float.NaN;
                if (alignment == PlaceholderAlignment.Baseline)
                {
                    if (tag == "button") baseline = FirstBaseline(node);
                    else if (tag == "img" && Alt(node) is { LineCount: > 0 } alt)
                        baseline = b.Style.PaddingTop + alt.GetLine(0).Baseline;
                    else if (b.Style.Ruby && b.Flow is FragmentFlow { Rows.Count: > 0 } ruby)
                        baseline = FirstBaseline(node) + ruby.Top(0);
                    else if (tag is "input" or "select")
                        baseline = ControlBaseline(node, tag, b.Style, b.Local.Height);
                }
                if (alignment == PlaceholderAlignment.Baseline && float.IsNaN(baseline) &&
                    b.Style.Display == BoxDisplay.InlineBlock && !b.Style.Clip &&
                    b.Flow is { Rows.Count: > 0 } flow && flow.Rows[^1].Inline is { Layout.LineCount: > 0 } line)
                    baseline = b.Style.PaddingTop + flow.Top(flow.Rows.Count - 1) +
                        line.Layout.GetLine(line.Layout.LineCount - 1).Baseline - line.TrimTop;
                builder.AddPlaceholder(new PlaceholderStyle(b.Local.Width + b.Style.MarginLeft + b.Style.MarginRight,
                    b.Local.Height + b.Style.MarginTop + b.Style.MarginBottom, alignment, baseline + b.Style.MarginTop, shift));
                objects.Add(node);
                afterSpace = false;
                offset++;
                return;
            }
            b.Local = default;
            inkOverflow = Math.Max(inkOverflow, EffectOverflow(b.Style));
            int range = ranges.Count;
            ranges.Add(default);
            shift += InlineShift(b.Style, _boxes[parent].Style);
            int edges = -1;
            if (tag != "#text" && b.Style.Display == BoxDisplay.Inline)
            {
                float left = b.Style.MarginLeft + b.Style.PaddingLeft, right = b.Style.MarginRight + b.Style.PaddingRight;
                if (left != 0 || right != 0)
                {
                    bool rtl = b.Style.Options?.Get("direction") == "rtl";
                    edges = builder.PushStyle(Font(b.Style, shift), rtl ? new InlineBoxEdges(right, left) : new InlineBoxEdges(left, right));
                    edgeDepth++;
                }
            }
            AppendGenerated(node, true, shift);
            if (tag is "#text" or "br" or "wbr")
            {
                string value = tag == "br" ? "\u2028" : tag == "wbr" ? "\u200b" : _dom.TextContent(node);
                if (value.Length != 0)
                {
                    bool leading = tryInitial && !content && tag == "#text" && objects.Count == 0;
                    if (!content) content = !OnlyCollapsible(value, b.Style.WhiteSpace);
                    bool push = PushRun(b.Style, shift, value);
                    int[]? offsets = null;
                    if (mixed) offsets = AddMixedText(builder, value, b.Style.WhiteSpace, ref afterSpace);
                    else if (leading && content && ShapeInitial(owner, node, value, builder, shift, owners.Count, out initialSpan))
                        tryInitial = false;
                    else if (start == 0 && root.Visual is { InitialLetter: > 1 } initial && tag == "#text")
                    {
                        int firstLetter = value.Length - value.AsSpan().TrimStart().Length;
                        if (firstLetter != 0) builder.AddText(value[..firstLetter]);
                        if (firstLetter < value.Length)
                        {
                            int stop = firstLetter + System.Globalization.StringInfo.GetNextTextElementLength(value.AsSpan(firstLetter));
                            float size = Math.Min(16_777_216, b.Style.FontSize + (initial.InitialLetter - 1) * root.LineHeight);
                            builder.PushStyle(Font(b.Style with { FontSize = size, LineHeight = size }, shift));
                            builder.AddText(value[firstLetter..stop]);
                            builder.Pop();
                            if (stop < value.Length) builder.AddText(value[stop..]);
                        }
                    }
                    else builder.AddText(value);
                    if (push) builder.Pop();
                    offset = builder.Length;
                    if (start < offset)
                    {
                        if (owners.Count != 0) breaks.Add(start);
                        labels.Add(owners.Count);
                        owners.Add(node);
                        runs.Add(new(start, offset, offsets));
                    }
                }
            }
            else for (int c = _dom.FlatFirst(node); c >= 0; c = _dom.FlatNext(c)) AppendInline(c, node, shift);
            AppendGenerated(node, false, shift);
            if (edges >= 0) { builder.Pop(); edgeDepth--; }
            ranges[range] = (node, start, offset, shift, edges);
        }

        bool PushRun(in BoxStyle style, float shift, string value)
        {
            if (shift != 0 || !SameFont(root, style)) builder.PushStyle(Font(style, shift));
            else if (!System.Text.Ascii.IsValid(value)) builder.PushStyle(GlyphFont(root, formatting));
            else if (edgeDepth != 0) builder.PushStyle(formatting.TextStyle);
            else return false;
            return true;
        }

        void AppendGenerated(int node, bool before, float shift)
        {
            if ((_boxes[node].GeneratedText & (before ? 1 : 2)) == 0) return;
            if (GeneratedRun(node, before, out var style) is not { } value) return;
            if (value.Length == 0)
            {
                if (style.Flow?.Edges is { } edges) style = edges.Resolve(style, width);
                var size = EmptyInlineSize(style, width, height);
                shift += InlineShift(style, _boxes[node].Style, placeholder: true);
                builder.AddPlaceholder(new PlaceholderStyle(Math.Max(0, size.Width + style.MarginLeft + style.MarginRight),
                    Math.Max(0, size.Height + style.MarginTop + style.MarginBottom), InlineAlignment(style.Vertical), float.NaN, shift));
                inlinePseudos ??= [];
                inlinePseudos.Add(new(objects.Count + inlinePseudos.Count, style, size));
                content = true;
                afterSpace = false;
                inkOverflow = Math.Max(inkOverflow, EffectOverflow(style));
                offset++;
                return;
            }
            int start = offset;
            shift += InlineShift(style, _boxes[node].Style);
            bool push = PushRun(style, shift, value);
            if (mixed) AddMixedText(builder, value, style.WhiteSpace, ref afterSpace);
            else builder.AddText(value);
            if (push) builder.Pop();
            offset = builder.Length;
            if (start >= offset) return;
            (generated ??= [])[owners.Count] = (style.Foreground, style.Invisible, style.TextShadow);
            inkOverflow = Math.Max(inkOverflow, EffectOverflow(style));
            content |= !OnlyCollapsible(value, style.WhiteSpace);
            if (owners.Count != 0) breaks.Add(start);
            labels.Add(owners.Count);
            owners.Add(node);
            runs.Add(new(start, offset, null));
        }
    }

    private static int[]? AddMixedText(ParagraphBuilder builder, string value, WhiteSpace mode, ref bool afterSpace)
    {
        if (mode is WhiteSpace.Pre or WhiteSpace.PreWrap or WhiteSpace.BreakSpaces || value == "\u2028")
        {
            builder.AddText(value);
            afterSpace = value[^1] is '\n' or '\r' or '\u2028';
            return null;
        }
        List<int>? map = null;
        int written = 0;
        ReadOnlySpan<char> text = value;
        while (!text.IsEmpty)
        {
            int end = text.IndexOfAny(" \t\r\n\f");
            if (end < 0) end = text.Length;
            if (end != 0)
            {
                builder.AddText(text[..end]);
                if (map != null) for (int i = 1; i <= end; i++) map.Add(value.Length - text.Length + i);
                written += end;
                afterSpace = false;
                text = text[end..];
                if (text.IsEmpty) break;
            }
            bool hard = mode == WhiteSpace.PreLine && text[0] is '\n' or '\r';
            if (hard || !afterSpace)
            {
                builder.AddText(hard ? "\n" : " ");
                written++;
                map?.Add(value.Length - text.Length + 1);
            }
            else
            {
                map ??= [.. Enumerable.Range(0, written + 1)];
                map[^1] = value.Length - text.Length + 1;
            }
            afterSpace = true;
            text = text[1..];
        }
        return map?.ToArray();
    }
}
