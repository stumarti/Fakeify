using System.Runtime.InteropServices;
using System.Text;
using Fakeify.Core;

namespace Fakeify.App;

/// <summary>
/// Plain-text editor that can paint a background colour behind chosen ranges (the values Fakeify changed).
/// Built on RichTextBox, but always pastes and copies plain text.
/// </summary>
internal sealed class HighlightBox : RichTextBox
{
    private const int EM_GETFIRSTVISIBLELINE = 0xCE;
    private const int EM_LINESCROLL = 0xB6;
    private const int WM_SETREDRAW = 0x0B;

    [DllImport("user32.dll", CharSet = CharSet.Auto)]
    private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

    private bool _programmatic;
    private IReadOnlyList<TextSpan> _spans = Array.Empty<TextSpan>();

    public Color HighlightColor { get; set; } = Color.FromArgb(255, 236, 153);
    public Color TextColor { get; set; } = Color.FromArgb(30, 30, 40);

    /// <summary>The highlighted ranges currently shown (offsets into <see cref="Control.Text"/>).</summary>
    public IReadOnlyList<TextSpan> Highlights => _spans;

    /// <summary>Raised when the user (not the program) changes the text.</summary>
    public event EventHandler? UserEdited;

    /// <summary>Raised after the user pastes text (keyboard or right-click menu).</summary>
    public event EventHandler? Pasted;

    public HighlightBox()
    {
        DetectUrls = false;
        WordWrap = false;
        ScrollBars = RichTextBoxScrollBars.Both;
        BorderStyle = BorderStyle.None;
        AcceptsTab = true;
        HideSelection = false;
        EnableAutoDragDrop = false;
        MaxLength = int.MaxValue;
        LanguageOption = RichTextBoxLanguageOptions.UIFonts; // don't swap fonts for non-Latin text
        ContextMenuStrip = BuildMenu();
    }

    /// <summary>RichTextBox stores line breaks as "\n"; all offsets use that form.</summary>
    public static string Normalize(string s) => s.Replace("\r\n", "\n").Replace('\r', '\n');

    /// <summary>Replace the whole content, highlighting the given ranges (or nothing).</summary>
    public void SetContent(string text, IReadOnlyList<TextSpan>? spans, bool keepScroll = false)
    {
        text = Normalize(text);
        int line = keepScroll ? FirstVisibleLine : 0;
        int selStart = SelectionStart, selLength = SelectionLength;
        _spans = spans ?? Array.Empty<TextSpan>();
        _programmatic = true;
        SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        try
        {
            Rtf = BuildRtf(text, _spans);
            if (keepScroll)
            {
                Select(Math.Min(selStart, TextLength), Math.Min(selLength, Math.Max(0, TextLength - selStart)));
                ScrollToLine(line);
            }
            else Select(0, 0);
        }
        finally
        {
            _programmatic = false;
            SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
            Invalidate();
        }
    }

    public void ClearHighlights()
    {
        if (_spans.Count > 0) SetContent(Text, null, keepScroll: true);
    }

    public int FirstVisibleLine => IsHandleCreated ? (int)SendMessage(Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero) : 0;

    public void ScrollToLine(int line)
    {
        if (!IsHandleCreated) return;
        int delta = line - FirstVisibleLine;
        if (delta != 0) SendMessage(Handle, EM_LINESCROLL, IntPtr.Zero, (IntPtr)delta);
    }

    /// <summary>Select the next (or previous) highlighted range after the caret. Returns false if there are none.</summary>
    public bool GoToChange(bool forward)
    {
        if (_spans.Count == 0) return false;
        int caret = SelectionStart + (forward ? SelectionLength : 0);
        TextSpan target = forward
            ? _spans.FirstOrDefault(s => s.Start >= caret && !(s.Start == SelectionStart && s.Length == SelectionLength), _spans[0])
            : _spans.LastOrDefault(s => s.Start < SelectionStart, _spans[^1]);
        Select(target.Start, target.Length);
        ScrollToCaret();
        return true;
    }

    protected override void OnTextChanged(EventArgs e)
    {
        base.OnTextChanged(e);
        if (!_programmatic)
        {
            // Highlights no longer match once the user edits; drop them.
            if (_spans.Count > 0) ClearHighlights();
            UserEdited?.Invoke(this, EventArgs.Empty);
        }
    }

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        // Always paste plain text, never formatting.
        if (keyData is (Keys.Control | Keys.V) or (Keys.Shift | Keys.Insert))
        {
            PastePlain();
            return true;
        }
        return base.ProcessCmdKey(ref msg, keyData);
    }

    private void PastePlain()
    {
        if (ReadOnly || !Clipboard.ContainsText()) return;
        SelectionBackColor = BackColor;
        SelectedText = Normalize(Clipboard.GetText());
        Pasted?.Invoke(this, EventArgs.Empty);
    }

    private void CopyPlain()
    {
        string text = SelectionLength > 0 ? SelectedText : "";
        if (text.Length > 0) Clipboard.SetText(text.Replace("\n", "\r\n"));
    }

    private ContextMenuStrip BuildMenu()
    {
        var menu = new ContextMenuStrip();
        var undo = new ToolStripMenuItem("Undo", null, (_, _) => Undo());
        var cut = new ToolStripMenuItem("Cut", null, (_, _) => { CopyPlain(); SelectedText = ""; });
        var copy = new ToolStripMenuItem("Copy", null, (_, _) => CopyPlain());
        var paste = new ToolStripMenuItem("Paste", null, (_, _) => PastePlain());
        var all = new ToolStripMenuItem("Select all", null, (_, _) => SelectAll());
        menu.Items.AddRange(new ToolStripItem[] { undo, new ToolStripSeparator(), cut, copy, paste, new ToolStripSeparator(), all });
        menu.Opening += (_, _) =>
        {
            undo.Enabled = !ReadOnly && CanUndo;
            cut.Enabled = !ReadOnly && SelectionLength > 0;
            copy.Enabled = SelectionLength > 0;
            paste.Enabled = !ReadOnly && Clipboard.ContainsText();
        };
        return menu;
    }

    private string BuildRtf(string text, IReadOnlyList<TextSpan> spans)
    {
        var sb = new StringBuilder(text.Length + spans.Count * 24 + 256);
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\uc1{\fonttbl{\f0\fmodern\fcharset0 ")
          .Append(Font.Name.Replace(@"\", "").Replace("{", "").Replace("}", "").Replace(";", ""))
          .Append(";}}");
        sb.Append(@"{\colortbl ;")
          .Append($@"\red{HighlightColor.R}\green{HighlightColor.G}\blue{HighlightColor.B};")
          .Append($@"\red{TextColor.R}\green{TextColor.G}\blue{TextColor.B};}}");
        sb.Append(@"\pard\plain\f0\fs").Append((int)Math.Round(Font.SizeInPoints * 2)).Append(@"\cf2 ");

        var ordered = spans.Where(s => s.Length > 0 && s.Start < text.Length).OrderBy(s => s.Start).ToList();
        int si = 0;
        bool open = false;
        int openEnd = 0;
        for (int i = 0; i < text.Length; i++)
        {
            if (open && i == openEnd) { sb.Append('}'); open = false; }
            while (!open && si < ordered.Count && ordered[si].End <= i) si++;
            if (!open && si < ordered.Count && ordered[si].Start <= i)
            {
                sb.Append(@"{\highlight1 ");
                open = true;
                openEnd = Math.Min(text.Length, ordered[si].End);
                si++;
            }

            char c = text[i];
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '{': sb.Append(@"\{"); break;
                case '}': sb.Append(@"\}"); break;
                case '\n':
                    // Close the highlight before the paragraph break so it doesn't bleed into the next line.
                    if (open) { sb.Append('}'); sb.Append("\\par\r\n"); sb.Append(@"{\highlight1 "); }
                    else sb.Append("\\par\r\n");
                    break;
                case '\t': sb.Append(@"\tab "); break;
                default:
                    if (c < 0x20) break;
                    if (c < 0x80) sb.Append(c);
                    else sb.Append(@"\u").Append((short)c).Append('?');
                    break;
            }
        }
        if (open) sb.Append('}');
        sb.Append('}');
        return sb.ToString();
    }
}
