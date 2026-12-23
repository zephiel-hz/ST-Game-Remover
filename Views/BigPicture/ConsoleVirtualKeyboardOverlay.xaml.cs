using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SteamPluginManager.Services.Input;

namespace SteamPluginManager.Views.BigPicture
{
    public partial class ConsoleVirtualKeyboardOverlay : UserControl
    {
        private enum KeyboardLayer
        {
            Lower,
            Upper,
            Symbols
        }

        private sealed record KeySpec(string Label, string ActionKind, string? Value = null, double Weight = 1.0);

        private sealed class KeyVisual
        {
            public required KeySpec Spec { get; init; }
            public required Border Border { get; init; }
            public required TextBlock Label { get; init; }
        }

        private static readonly KeySpec[][] LowerRows =
        {
            RowWithTrailing(CharsRow("1", "2", "3", "4", "5", "6", "7", "8", "9", "0"), new KeySpec("⌫", "Back", Weight: 1.4)),
            CharsRow("q", "w", "e", "r", "t", "y", "u", "i", "o", "p", "-"),
            CharsRow("a", "s", "d", "f", "g", "h", "j", "k", "l", ".", "/"),
            new[]
            {
                new KeySpec("⇧", "Shift", Weight: 1.35),
                new KeySpec("z", "Char", "z"),
                new KeySpec("x", "Char", "x"),
                new KeySpec("c", "Char", "c"),
                new KeySpec("v", "Char", "v"),
                new KeySpec("b", "Char", "b"),
                new KeySpec("n", "Char", "n"),
                new KeySpec("m", "Char", "m"),
                new KeySpec("_", "Char", "_"),
                new KeySpec(":", "Char", ":"),
                new KeySpec("Clear", "Clear", Weight: 1.35)
            },
            new[]
            {
                new KeySpec("123/#@", "Symbols", Weight: 1.6),
                new KeySpec("Space", "Space", Weight: 5.4),
                new KeySpec("Done", "Done", Weight: 2.0)
            }
        };

        private static readonly KeySpec[][] UpperRows = BuildUpperRows();

        private static readonly KeySpec[][] SymbolRows =
        {
            RowWithTrailing(CharsRow("1", "2", "3", "4", "5", "6", "7", "8", "9", "0"), new KeySpec("⌫", "Back", Weight: 1.4)),
            CharsRow("!", "@", "#", "$", "%", "^", "&", "*", "(", ")", "-"),
            CharsRow("+", "=", "[", "]", "{", "}", "|", "\\", ";", ":", "/"),
            new[]
            {
                new KeySpec("ABC", "Alpha", Weight: 1.35),
                new KeySpec("'", "Char", "'"),
                new KeySpec("\"", "Char", "\""),
                new KeySpec(",", "Char", ","),
                new KeySpec(".", "Char", "."),
                new KeySpec("<", "Char", "<"),
                new KeySpec(">", "Char", ">"),
                new KeySpec("?", "Char", "?"),
                new KeySpec("_", "Char", "_"),
                new KeySpec("~", "Char", "~"),
                new KeySpec("Clear", "Clear", Weight: 1.35)
            },
            new[]
            {
                new KeySpec("ABC", "Alpha", Weight: 1.6),
                new KeySpec("Space", "Space", Weight: 5.4),
                new KeySpec("Done", "Done", Weight: 2.0)
            }
        };

        private static readonly Brush KeyBgNormal = FreezeBrush(Color.FromRgb(0x16, 0x19, 0x22));
        private static readonly Brush KeyBgSpecial = FreezeBrush(Color.FromRgb(0x1D, 0x21, 0x2C));
        private static readonly Brush KeyBgFocused = FreezeBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        private static readonly Brush KeyBorderNormal = FreezeBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF));
        private static readonly Brush KeyBorderFocused = FreezeBrush(Color.FromRgb(0xFF, 0xFF, 0xFF));
        private static readonly Brush KeyFgNormal = FreezeBrush(Color.FromRgb(0xF8, 0xFA, 0xFC));
        private static readonly Brush KeyFgFocused = FreezeBrush(Color.FromRgb(0x0B, 0x0D, 0x12));
        private static readonly Brush DoneBgNormal = FreezeBrush(Color.FromRgb(0x06, 0x5F, 0x46));
        private static readonly Brush DoneBorderNormal = FreezeBrush(Color.FromRgb(0x10, 0xB9, 0x81));

        private readonly List<List<KeyVisual>> _grid = new();
        private KeyboardLayer _layer = KeyboardLayer.Lower;
        private int _row = 1;
        private int _col = 0;

        public bool IsOpen => Visibility == Visibility.Visible;
        public TextBox? TargetTextBox { get; private set; }
        public event Action<TextBox?>? Closed;

        public ConsoleVirtualKeyboardOverlay()
        {
            InitializeComponent();
        }

        private static Brush FreezeBrush(Color c)
        {
            var b = new SolidColorBrush(c);
            b.Freeze();
            return b;
        }

        private static KeySpec[] CharsRow(params string[] chars)
        {
            var arr = new KeySpec[chars.Length];
            for (int i = 0; i < chars.Length; i++)
                arr[i] = new KeySpec(chars[i], "Char", chars[i]);
            return arr;
        }

        private static KeySpec[] RowWithTrailing(KeySpec[] prefix, KeySpec trailing)
        {
            var arr = new KeySpec[prefix.Length + 1];
            Array.Copy(prefix, arr, prefix.Length);
            arr[^1] = trailing;
            return arr;
        }

        private static KeySpec[][] BuildUpperRows()
        {
            var rows = new KeySpec[LowerRows.Length][];
            for (int r = 0; r < LowerRows.Length; r++)
            {
                rows[r] = new KeySpec[LowerRows[r].Length];
                for (int c = 0; c < LowerRows[r].Length; c++)
                {
                    var k = LowerRows[r][c];
                    if (k.ActionKind == "Char" && !string.IsNullOrEmpty(k.Value) && char.IsLetter(k.Value[0]))
                    {
                        string up = k.Value.ToUpperInvariant();
                        rows[r][c] = new KeySpec(up, "Char", up, k.Weight);
                    }
                    else
                    {
                        rows[r][c] = k;
                    }
                }
            }
            return rows;
        }

        public void Open(TextBox target, string? title = null, ControllerGlyphStyle glyphStyle = ControllerGlyphStyle.Keyboard)
        {
            TargetTextBox = target ?? throw new ArgumentNullException(nameof(target));
            TitleText.Text = string.IsNullOrWhiteSpace(title) ? "TEXT INPUT" : title.Trim().ToUpperInvariant();
            _layer = KeyboardLayer.Lower;

            bool numericHint = title != null && title.Contains("AppID", StringComparison.OrdinalIgnoreCase);
            _row = numericHint ? 0 : 1;
            _col = 0;

            UpdateGlyphs(glyphStyle);
            RebuildKeys();
            SyncPreviewFromTarget();
            Visibility = Visibility.Visible;
        }

        public void Close()
        {
            if (Visibility != Visibility.Visible)
                return;

            Visibility = Visibility.Collapsed;
            var target = TargetTextBox;
            TargetTextBox = null;
            Closed?.Invoke(target);
        }

        public void UpdateGlyphs(ControllerGlyphStyle style)
        {
            ControllerPrompts p = ControllerPromptMap.GetPrompts(style);
            HintConfirmGlyph.Text = p.Confirm;
            HintTertiaryGlyph.Text = p.Tertiary;
            HintSecondaryGlyph.Text = p.Secondary;
            HintShiftGlyph.Text = p.PrevTab;
            HintSymGlyph.Text = p.NextTab;
            HintBackGlyph.Text = p.Back;
        }

        public bool HandleAction(GamepadAction action)
        {
            if (!IsOpen)
                return false;

            switch (action)
            {
                case GamepadAction.Left:
                    MoveCursor(0, -1);
                    return true;
                case GamepadAction.Right:
                    MoveCursor(0, 1);
                    return true;
                case GamepadAction.Up:
                    MoveCursor(-1, 0);
                    return true;
                case GamepadAction.Down:
                    MoveCursor(1, 0);
                    return true;
                case GamepadAction.Confirm:
                    if (_row >= 0 && _row < _grid.Count && _col >= 0 && _col < _grid[_row].Count)
                        ActivateKey(_grid[_row][_col].Spec);
                    return true;
                case GamepadAction.TertiaryAction:
                case GamepadAction.RightStickClick:
                    Backspace();
                    return true;
                case GamepadAction.SecondaryAction:
                case GamepadAction.NextTrigger:
                    AppendText(" ");
                    return true;
                case GamepadAction.PrevTab:
                case GamepadAction.PrevTrigger:
                case GamepadAction.LeftStickClick:
                    _layer = _layer == KeyboardLayer.Upper ? KeyboardLayer.Lower : KeyboardLayer.Upper;
                    RebuildKeys();
                    return true;
                case GamepadAction.NextTab:
                    _layer = _layer == KeyboardLayer.Symbols ? KeyboardLayer.Lower : KeyboardLayer.Symbols;
                    RebuildKeys();
                    return true;
                case GamepadAction.Back:
                case GamepadAction.Menu:
                case GamepadAction.Guide:
                    Close();
                    return true;
                default:
                    return false;
            }
        }

        public void AppendText(string? text)
        {
            if (TargetTextBox == null || string.IsNullOrEmpty(text))
                return;

            string current = TargetTextBox.Text ?? string.Empty;
            string next = current + text;
            if (TargetTextBox.MaxLength > 0 && next.Length > TargetTextBox.MaxLength)
                next = next[..TargetTextBox.MaxLength];

            TargetTextBox.Text = next;
            TargetTextBox.CaretIndex = next.Length;
            SyncPreviewFromTarget();
        }

        public void Backspace()
        {
            if (TargetTextBox == null)
                return;

            string current = TargetTextBox.Text ?? string.Empty;
            if (current.Length == 0)
                return;

            TargetTextBox.Text = current[..^1];
            TargetTextBox.CaretIndex = TargetTextBox.Text.Length;
            SyncPreviewFromTarget();
        }

        public void ClearText()
        {
            if (TargetTextBox == null)
                return;

            TargetTextBox.Text = string.Empty;
            TargetTextBox.CaretIndex = 0;
            SyncPreviewFromTarget();
        }

        private void MoveCursor(int dRow, int dCol)
        {
            if (_grid.Count == 0)
                return;

            if (dRow != 0)
            {
                double prevNorm = _grid[_row].Count > 1 ? _col / (double)(_grid[_row].Count - 1) : 0.5;
                _row = (_row + dRow + _grid.Count) % _grid.Count;
                int maxCol = _grid[_row].Count - 1;
                _col = Math.Clamp((int)Math.Round(prevNorm * maxCol), 0, maxCol);
            }
            else if (dCol != 0)
            {
                int count = _grid[_row].Count;
                _col = (_col + dCol + count) % count;
            }

            UpdateFocusVisuals();
        }

        private void ActivateKey(KeySpec spec)
        {
            switch (spec.ActionKind)
            {
                case "Char":
                    AppendText(spec.Value);
                    break;
                case "Space":
                    AppendText(" ");
                    break;
                case "Back":
                    Backspace();
                    break;
                case "Clear":
                    ClearText();
                    break;
                case "Shift":
                    _layer = _layer == KeyboardLayer.Upper ? KeyboardLayer.Lower : KeyboardLayer.Upper;
                    RebuildKeys();
                    break;
                case "Symbols":
                    _layer = KeyboardLayer.Symbols;
                    RebuildKeys();
                    break;
                case "Alpha":
                    _layer = KeyboardLayer.Lower;
                    RebuildKeys();
                    break;
                case "Done":
                    Close();
                    break;
            }
        }

        private void RebuildKeys()
        {
            RowsHost.Children.Clear();
            _grid.Clear();

            ModeLabelText.Text = _layer switch
            {
                KeyboardLayer.Upper => "ABC",
                KeyboardLayer.Symbols => "#@!",
                _ => "abc"
            };

            KeySpec[][] specRows = _layer switch
            {
                KeyboardLayer.Upper => UpperRows,
                KeyboardLayer.Symbols => SymbolRows,
                _ => LowerRows
            };

            for (int r = 0; r < specRows.Length; r++)
            {
                var rowGrid = new Grid { Margin = new Thickness(0, 0, 0, r == specRows.Length - 1 ? 0 : 7) };
                var rowVisuals = new List<KeyVisual>(specRows[r].Length);

                for (int c = 0; c < specRows[r].Length; c++)
                {
                    var key = specRows[r][c];
                    rowGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(key.Weight, GridUnitType.Star) });

                    var text = new TextBlock
                    {
                        Text = key.Label,
                        FontSize = key.Label.Length > 2 ? 13 : 16,
                        FontWeight = key.ActionKind == "Char" ? FontWeights.SemiBold : FontWeights.Bold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center
                    };

                    var border = new Border
                    {
                        Height = 46,
                        Margin = new Thickness(c == 0 ? 0 : 3.5, 0, c == specRows[r].Length - 1 ? 0 : 3.5, 0),
                        CornerRadius = new CornerRadius(10),
                        BorderThickness = new Thickness(1.5),
                        Cursor = Cursors.Hand,
                        Child = text
                    };

                    int capturedR = r;
                    int capturedC = c;
                    border.MouseLeftButtonDown += (_, e) =>
                    {
                        e.Handled = true;
                        _row = capturedR;
                        _col = capturedC;
                        UpdateFocusVisuals();
                        ActivateKey(key);
                    };

                    Grid.SetColumn(border, c);
                    rowGrid.Children.Add(border);
                    rowVisuals.Add(new KeyVisual { Spec = key, Border = border, Label = text });
                }

                RowsHost.Children.Add(rowGrid);
                _grid.Add(rowVisuals);
            }

            _row = Math.Clamp(_row, 0, Math.Max(0, _grid.Count - 1));
            if (_grid.Count > 0)
                _col = Math.Clamp(_col, 0, Math.Max(0, _grid[_row].Count - 1));

            UpdateFocusVisuals();
        }

        private void UpdateFocusVisuals()
        {
            for (int r = 0; r < _grid.Count; r++)
            {
                for (int c = 0; c < _grid[r].Count; c++)
                {
                    var kv = _grid[r][c];
                    bool focused = r == _row && c == _col;
                    bool isDone = kv.Spec.ActionKind == "Done";
                    bool isSpecial = kv.Spec.ActionKind != "Char" && kv.Spec.ActionKind != "Space";

                    if (focused)
                    {
                        kv.Border.Background = KeyBgFocused;
                        kv.Border.BorderBrush = KeyBorderFocused;
                        kv.Label.Foreground = KeyFgFocused;
                    }
                    else if (isDone)
                    {
                        kv.Border.Background = DoneBgNormal;
                        kv.Border.BorderBrush = DoneBorderNormal;
                        kv.Label.Foreground = KeyFgNormal;
                    }
                    else
                    {
                        kv.Border.Background = isSpecial ? KeyBgSpecial : KeyBgNormal;
                        kv.Border.BorderBrush = KeyBorderNormal;
                        kv.Label.Foreground = KeyFgNormal;
                    }
                }
            }
        }

        private void SyncPreviewFromTarget()
        {
            string txt = TargetTextBox?.Text ?? string.Empty;
            PreviewText.Text = txt;
            PreviewPlaceholder.Visibility = string.IsNullOrEmpty(txt) ? Visibility.Visible : Visibility.Collapsed;
            PreviewScroll.ScrollToRightEnd();
        }

        private void Backdrop_Click(object sender, MouseButtonEventArgs e) => Close();
        private void Card_Click(object sender, MouseButtonEventArgs e) => e.Handled = true;
    }
}
