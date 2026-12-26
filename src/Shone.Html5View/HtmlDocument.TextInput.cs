using System.Globalization;
using AwAUI;
using AwAUI.Platform;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private int _textControl = -1;
    private HtmlDocumentTextInputClient? _textClient;
    internal ITextInputClient? ActiveTextInputClient => _textControl > 0 ? _textClient ??= new(this) : null;

    private string? _committedText;
    private int _selectionAnchor = -1;

    private void SetTextControl(int id, int previous, int next)
    {
        if (id > 0 && !_dom.IsEditable(id)) id = -1;
        bool endComposition = false, change = false;
        if (_textControl != id)
        {
            if (_textControl > 0)
            {
                if (_textClient?.Composition != null)
                {
                    _textClient.CancelComposition(notify: false);
                    endComposition = true;
                }
                change = _committedText != _dom.FormValue(_textControl);
            }
            _selectionAnchor = -1;
            _textControl = id;
            _committedText = id > 0 ? _dom.FormValue(id) : null;
        }
        // A script can move focus from inside an input listener. Finish the
        // transition on that JS stack, without entering the engine recursively.
        if (previous != next || endComposition || change)
            _script?.QueueFocus(previous, next, endComposition, change);
    }

    private void OnFormValueChanged(int id)
    {
        if (Tree.ChoiceMenuOwner == id) Tree.CloseChoiceMenu();
        if (id == _textControl && _textClient?.IsEditing != true)
        {
            _textClient?.ForgetComposition();
            _committedText = _dom.FormValue(id);
        }
        Request();
    }

    private bool HandleEditingKey(int id, string key, bool shift, bool control, Action<string>? copy)
    {
        var client = _textClient ??= new(this);
        if (client.Composition != null)
        {
            if (key == "Escape") client.CancelComposition();
            return key is "Escape" or "Enter" or "Backspace" or "Delete" or "ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown";
        }
        string value = _dom.FormValue(id);
        var (start, end) = _dom.FormSelection(id);
        if (control)
        {
            if (key is "a" or "A") { client.Selection = new(0, value.Length); return true; }
            if (key is "c" or "C" or "x" or "X")
            {
                if (start != end && copy != null && !client.Options.IsSensitive)
                {
                    copy(value[start..end]);
                    if (key is "x" or "X" && id == _textControl) client.Edit(new(start, end), "", "deleteByCut");
                }
                return true;
            }
            if (key is not ("Home" or "End")) return false;
        }
        if (key == "Enter")
        {
            if (_dom.Tag(id) == "textarea") client.Edit(new(start, end), "\n", "insertLineBreak");
            else
            {
                if (_committedText != value)
                {
                    _committedText = value;
                    _script?.DispatchInput("change", id);
                }
                if (_textControl == id && Tree.Focused == id) _script?.DispatchInput("@submit", id);
            }
            return true;
        }
        if (key is "Backspace" or "Delete")
        {
            bool back = key == "Backspace";
            if (start == end)
            {
                if (back) start = Previous(start);
                else end = Next(end);
            }
            if (start != end) client.Edit(new(start, end), "", back ? "deleteContentBackward" : "deleteContentForward");
            return true;
        }
        if (key is not ("ArrowLeft" or "ArrowRight" or "Home" or "End" or "ArrowUp" or "ArrowDown")) return false;
        bool multiline = _dom.Tag(id) == "textarea";
        int anchor = _selectionAnchor == end ? end : start;
        int offset = anchor == start ? end : start;
        int left = !multiline || offset == 0 ? 0 : value.LastIndexOf('\n', offset - 1) + 1;
        int right = multiline ? value.IndexOf('\n', offset) : -1;
        if (right < 0) right = value.Length;
        int next = key switch
        {
            "ArrowLeft" => !shift && start != end ? start : Previous(offset),
            "ArrowRight" => !shift && start != end ? end : Next(offset),
            "Home" => control ? 0 : left,
            "End" => control ? value.Length : right,
            "ArrowUp" => left < 2 ? 0 : Math.Min(left - 1, value.LastIndexOf('\n', left - 2) + 1 + offset - left),
            _ => right == value.Length ? right : Math.Min(value.IndexOf('\n', right + 1) is >= 0 and var lineEnd ? lineEnd : value.Length,
                right + 1 + offset - left)
        };
        if (!shift) anchor = next;
        client.Selection = new(Math.Min(anchor, next), Math.Max(anchor, next));
        _selectionAnchor = anchor;
        return true;

        int Next(int index) => index >= value.Length ? value.Length : index + StringInfo.GetNextTextElementLength(value.AsSpan(index));
        int Previous(int index)
        {
            if (index <= 0) return 0;
            if (value[index - 1] < 128 && value[index - 1] != '\n') return index - 1;
            var prefix = value.AsSpan(0, index);
            int pos = 0, last;
            do
            {
                last = pos;
                pos += StringInfo.GetNextTextElementLength(prefix[pos..]);
            } while (pos < index);
            return last;
        }
    }

    internal bool TextControlInput(string text)
    {
        Check();
        if (_textControl <= 0) return false;
        (_textClient ??= new(this)).Commit(text);
        return true;
    }

    private sealed class HtmlDocumentTextInputClient(HtmlDocument owner) : ITextInputClient
    {
        private int Id => owner._textControl;
        private string? _compositionOriginal;
        private TextInputRange _compositionSelection;
        private int _compositionStart, _compositionLength;
        internal bool IsEditing { get; private set; }

        private void Write(int id, string value)
        {
            IsEditing = true;
            try { owner._dom.SetFormValue(id, value); }
            finally { IsEditing = false; }
        }

        public TextInputOptions Options
        {
            get
            {
                int id = Id;
                bool multiline = id > 0 && owner._dom.Tag(id) == "textarea";
                string? type = id > 0 ? owner._dom.Attribute(id, "type")?.ToLowerInvariant() : null;
                var content = type switch
                {
                    "email" => TextInputContentType.Email,
                    "url" => TextInputContentType.Url,
                    "number" => TextInputContentType.Number,
                    "tel" => TextInputContentType.Phone,
                    "search" => TextInputContentType.Search,
                    "password" => TextInputContentType.Password,
                    _ => TextInputContentType.Text
                };
                return new TextInputOptions(multiline ? TextInputContentType.Text : content, multiline)
                {
                    IsReadOnly = id <= 0 || !owner._dom.IsEditable(id),
                    IsSensitive = content == TextInputContentType.Password,
                    ShowSuggestions = content != TextInputContentType.Password,
                    AutoCapitalization = TextInputAutoCapitalization.None
                };
            }
        }

        public int Length => Value.Length;
        public TextInputRange Selection
        {
            get { if (Id <= 0) return default; var range = owner._dom.FormSelection(Id); return new(range.Start, range.End); }
            set
            {
                if (Id <= 0) return;
                owner._selectionAnchor = -1;
                owner._dom.SetFormSelection(Id, value.Start, value.End);
                owner.Tree.ChangedPixels(Id);
                owner.Request();
            }
        }
        public TextInputRange? Composition => _compositionOriginal == null ? null : new(_compositionStart, _compositionStart + _compositionLength);
        private string Value => Id > 0 ? owner._dom.FormValue(Id) : "";

        public string GetText(TextInputRange range)
        {
            string value = Value;
            range = range.Clamp(value.Length);
            return range.Length == 0 ? "" : value.Substring(range.Start, range.Length);
        }

        public Rect GetCaretRect() => Id > 0 ? owner.Tree.FormControlTextBounds(Id, Selection.End, Selection.End) : default;
        public Rect GetTextBounds(TextInputRange range) => Id > 0 ? owner.Tree.FormControlTextBounds(Id, range.Start, range.End) : default;

        public void SetComposition(string text, TextInputRange selection)
        {
            if (Id < 0 || Options.IsReadOnly || text.Length > 1_048_576) return;
            int id = Id;
            if (text.Length == 0)
            {
                CancelComposition();
                return;
            }
            if (_compositionOriginal == null)
            {
                var range = owner._dom.FormSelection(id);
                _compositionSelection = new(range.Start, range.End);
                _compositionOriginal = owner._dom.FormValue(id).Substring(range.Start, range.End - range.Start);
                _compositionStart = range.Start;
                _compositionLength = range.End - range.Start;
                owner._script?.DispatchControlInput("compositionstart", id, "", "");
                if (Id != id || _compositionOriginal == null) return;
            }
            string current = owner._dom.FormValue(id);
            int length = Math.Min(_compositionLength, Math.Max(0, current.Length - _compositionStart));
            if (_compositionStart > current.Length || current.Length - length + text.Length > 1_048_576)
            {
                CancelComposition();
                return;
            }
            string next = current.Remove(_compositionStart, length).Insert(_compositionStart, text);
            Write(id, next);
            _compositionLength = text.Length;
            selection = selection.Clamp(text.Length);
            owner._dom.SetFormSelection(id, _compositionStart + selection.Start, _compositionStart + selection.End);
            owner._script?.DispatchControlInput("compositionupdate", id, "", text);
            if (Id == id && _compositionOriginal != null) owner._script?.DispatchControlInput("input", id, "insertCompositionText", text);
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }

        public void Commit(string text) => Edit(Composition ?? Selection, text, "insertText");

        public void ReplaceRange(TextInputRange range, string text)
        {
            int id = Id;
            CancelComposition();
            if (id == Id) Edit(range, text, "insertReplacementText");
        }

        internal void Edit(TextInputRange range, string text, string type)
        {
            int id = Id;
            if (id <= 0 || Options.IsReadOnly || text.Length > 1_048_576) return;
            bool composing = _compositionOriginal != null;
            string current = Value;
            range = range.Clamp(current.Length);
            if (text.AsSpan().ContainsAny('\r','\n'))
                text = owner._dom.Tag(id) == "textarea" ? text.ReplaceLineEndings("\n") : text.Replace("\r","").Replace("\n","");
            int limit = 1_048_576;
            if (int.TryParse(owner._dom.Attribute(id, "maxlength"), out int max) && max >= 0)
                limit = Math.Min(limit, max);
            int room = Math.Max(0, limit - current.Length + range.Length);
            if (text.Length > room)
            {
                if (room != 0 && char.IsHighSurrogate(text[room - 1])) room--;
                text = text[..room];
                if (room == 0 && !composing) return;
            }
            if (!composing && text.Length == 0 && range.Length == 0) return;
            if (owner._script?.DispatchControlInput("beforeinput", id, type, text) == false ||
                Id != id || Options.IsReadOnly || current != Value || composing != (_compositionOriginal != null)) return;
            string next = current.Remove(range.Start, range.Length).Insert(range.Start, text);
            Write(id, next);
            owner._dom.SetSelectorState(id, DomTree.SelectorState.Edited, true);
            int caret = range.Start + text.Length;
            Selection = new(caret, caret);
            if (composing)
            {
                ForgetComposition();
                owner._script?.DispatchControlInput("compositionend", id, "", text);
            }
            owner._script?.DispatchControlInput("input", id, type, text);
            // Re-read the list after the input handler has had a chance to replace its options.
            if (id == Id && owner.InlineSuggestionsEnabled && owner._dom.Attribute(id, "list") != null)
                owner.ShowChoices(id, filter: true);
        }

        internal void ForgetComposition()
        {
            _compositionOriginal = null;
            _compositionLength = 0;
        }

        internal void CancelComposition(bool notify = true)
        {
            if (_compositionOriginal == null || Id < 0) return;
            int id = Id;
            string current = owner._dom.FormValue(id);
            int length = Math.Min(_compositionLength, Math.Max(0, current.Length - _compositionStart));
            if (_compositionStart > current.Length)
            {
                ForgetComposition();
                return;
            }
            Write(id, current.Remove(_compositionStart, length).Insert(_compositionStart, _compositionOriginal));
            owner._dom.SetFormSelection(id, _compositionSelection.Start, _compositionSelection.End);
            _compositionOriginal = null;
            _compositionLength = 0;
            if (notify) owner._script?.DispatchControlInput("compositionend", id, "", "");
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }
    }
}
