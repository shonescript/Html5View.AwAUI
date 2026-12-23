using AwAUI;
using AwAUI.Platform;

namespace Shone.Html5;

public sealed partial class HtmlDocument
{
    private int _textControl = -1;
    private HtmlDocumentTextInputClient? _textClient;
    internal ITextInputClient? ActiveTextInputClient => _textControl > 0 ? _textClient ??= new(this) : null;

    private void SetTextControl(int id)
    {
        if (id > 0 && _dom.Tag(id) is not ("input" or "textarea")) id = -1;
        if (_textControl == id) return;
        if (_textClient is { } oldClient && _textControl > 0) oldClient.CancelComposition();
        _textControl = id;
        if (id > 0)
        {
            int end = _dom.FormValue(id).Length;
            _dom.SetFormSelection(id, end, end);
        }
    }

    private void OnFormValueChanged(int id)
    {
        if (id == _textControl && _textClient != null && !_textClient.IsEditing) _textClient.ForgetComposition();
        Request();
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
                    IsReadOnly = id < 0 || owner._dom.Attribute(id, "readonly") != null || owner._dom.Attribute(id, "disabled") != null,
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
            set { if (Id > 0) owner._dom.SetFormSelection(Id, value.Start, value.End); }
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
                owner._script?.DispatchControlInput("compositionstart", id, "", "");
            }
            string current = owner._dom.FormValue(id);
            int length = Math.Min(_compositionLength, Math.Max(0, current.Length - _compositionStart));
            string next = current.Remove(_compositionStart, length).Insert(_compositionStart, text);
            Write(id, next);
            _compositionLength = text.Length;
            selection = selection.Clamp(text.Length);
            owner._dom.SetFormSelection(id, _compositionStart + selection.Start, _compositionStart + selection.End);
            owner._script?.DispatchControlInput("compositionupdate", id, "", text);
            owner._script?.DispatchControlInput("input", id, "insertCompositionText", text);
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }

        public void Commit(string text)
        {
            if (Id < 0 || Options.IsReadOnly || text.Length > 1_048_576) return;
            int id = Id;
            string current = owner._dom.FormValue(id);
            int start, length;
            if (_compositionOriginal != null) { start = _compositionStart; length = _compositionLength; }
            else { var range = owner._dom.FormSelection(id); start = range.Start; length = range.End - range.Start; }
            if (owner._script?.DispatchControlInput("beforeinput", id, "insertText", text) == false) return;
            string next = current.Remove(start, length).Insert(start, text);
            Write(id, next);
            owner._dom.SetFormSelection(id, start + text.Length, start + text.Length);
            if (_compositionOriginal != null)
            {
                _compositionOriginal = null;
                _compositionLength = 0;
                owner._script?.DispatchControlInput("compositionend", id, "", text);
            }
            owner._script?.DispatchControlInput("input", id, "insertText", text);
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }

        public void ReplaceRange(TextInputRange range, string text)
        {
            if (Id < 0 || Options.IsReadOnly || text.Length > 1_048_576) return;
            int id = Id;
            CancelComposition();
            string current = owner._dom.FormValue(id);
            range = range.Clamp(current.Length);
            if (owner._script?.DispatchControlInput("beforeinput", id, "insertReplacementText", text) == false) return;
            Write(id, current.Remove(range.Start, range.Length).Insert(range.Start, text));
            owner._dom.SetFormSelection(id, range.Start + text.Length, range.Start + text.Length);
            owner._script?.DispatchControlInput("input", id, "insertReplacementText", text);
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }

        internal void ForgetComposition()
        {
            _compositionOriginal = null;
            _compositionLength = 0;
        }

        internal void CancelComposition()
        {
            if (_compositionOriginal == null || Id < 0) return;
            int id = Id;
            string current = owner._dom.FormValue(id);
            int length = Math.Min(_compositionLength, Math.Max(0, current.Length - _compositionStart));
            Write(id, current.Remove(_compositionStart, length).Insert(_compositionStart, _compositionOriginal));
            owner._dom.SetFormSelection(id, _compositionSelection.Start, _compositionSelection.End);
            _compositionOriginal = null;
            _compositionLength = 0;
            owner._script?.DispatchControlInput("compositionend", id, "", "");
            owner.Tree.ChangedPixels(id);
            owner.Request();
        }
    }
}
