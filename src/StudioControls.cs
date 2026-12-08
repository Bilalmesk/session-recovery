using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SessionRecovery.Studio
{
    internal static class Draw
    {
        public static GraphicsPath RoundRect(Rectangle rect, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int diameter = radius * 2;
            if (diameter > rect.Width) diameter = rect.Width;
            if (diameter > rect.Height) diameter = rect.Height;
            if (diameter <= 0)
            {
                path.AddRectangle(rect);
                return path;
            }
            path.AddArc(rect.X, rect.Y, diameter, diameter, 180, 90);
            path.AddArc(rect.Right - diameter, rect.Y, diameter, diameter, 270, 90);
            path.AddArc(rect.Right - diameter, rect.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(rect.X, rect.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        public static void FillRoundRect(Graphics graphics, Rectangle rect, int radius, Color color)
        {
            using (GraphicsPath path = RoundRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
            {
                graphics.FillPath(brush, path);
            }
        }

        public static void DrawRoundRect(Graphics graphics, Rectangle rect, int radius, Color color, float width)
        {
            using (GraphicsPath path = RoundRect(rect, radius))
            using (Pen pen = new Pen(color, width))
            {
                graphics.DrawPath(pen, path);
            }
        }

        public static Color Blend(Color from, Color to, double amount)
        {
            double t = Math.Max(0, Math.Min(1, amount));
            return Color.FromArgb(
                (int)Math.Round(from.A + ((to.A - from.A) * t)),
                (int)Math.Round(from.R + ((to.R - from.R) * t)),
                (int)Math.Round(from.G + ((to.G - from.G) * t)),
                (int)Math.Round(from.B + ((to.B - from.B) * t)));
        }
    }

    public class StudioCard : Panel
    {
        private Color _fillColor = Color.FromArgb(18, 25, 36);
        private Color _borderColor = Color.FromArgb(34, 45, 61);
        private Color _canvasColor = Color.FromArgb(8, 12, 18);
        private int _cornerRadius = 14;

        public Color FillColor
        {
            get { return _fillColor; }
            set { _fillColor = value; BackColor = value; Invalidate(); }
        }

        public Color BorderColor
        {
            get { return _borderColor; }
            set { _borderColor = value; Invalidate(); }
        }

        public Color CanvasColor
        {
            get { return _canvasColor; }
            set { _canvasColor = value; Invalidate(); }
        }

        public int CornerRadius
        {
            get { return _cornerRadius; }
            set { _cornerRadius = value; Invalidate(); }
        }

        public StudioCard()
        {
            // UserPaint: the rounded card is drawn here, not by WinForms.
            // AllPaintingInWmPaint + OptimizedDoubleBuffer: paint only in
            // WM_PAINT, into a buffer, so scrolling never shows partial frames.
            // Opaque: the card paints every pixel itself, so WinForms skips the
            // background erase that otherwise flickers during scrolling.
            // ResizeRedraw: keep the rounded edges crisp while the page resizes.
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
            BackColor = _fillColor;
            Padding = new Padding(1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.Clear(_canvasColor);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Draw.RoundRect(rect, _cornerRadius))
            using (SolidBrush brush = new SolidBrush(_fillColor))
            using (Pen pen = new Pen(_borderColor))
            {
                e.Graphics.FillPath(brush, path);
                e.Graphics.DrawPath(pen, path);
            }
        }
    }

    public class StudioSnapshotRow : StudioCard
    {
        private static readonly Font TimeFont = new Font("Segoe UI Semibold", 10f, FontStyle.Regular, GraphicsUnit.Point);
        private static readonly Font MetaFont = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        private static readonly Font GlyphFont = new Font("Segoe MDL2 Assets", 10f, FontStyle.Regular, GraphicsUnit.Point);
        private string _timeText = "";
        private string _metaText = "";
        private string _ageText = "";
        private string _approxLabel = "APPROX";
        private string _pinnedLabel = "PINNED";
        private bool _approximate;
        private bool _pinned;
        private bool _selected;
        private Color _textColor = Color.FromArgb(238, 244, 252);
        private Color _mutedColor = Color.FromArgb(151, 164, 181);
        private Color _subtleColor = Color.FromArgb(116, 132, 151);
        private Color _accentColor = Color.FromArgb(108, 99, 255);
        private Color _amberColor = Color.FromArgb(245, 184, 78);
        private Color _amberSoft = Color.FromArgb(55, 45, 26);
        private Color _pinnedSoft = Color.FromArgb(31, 31, 61);
        private Color _hoverBorderColor = Color.FromArgb(58, 72, 94);
        private bool _hover;
        private double _hoverAmount;
        private System.Windows.Forms.Timer _hoverTimer;

        public string TimeText { get { return _timeText; } set { _timeText = value ?? ""; Invalidate(); } }
        public string MetaText { get { return _metaText; } set { _metaText = value ?? ""; Invalidate(); } }
        public string AgeText { get { return _ageText; } set { _ageText = value ?? ""; Invalidate(); } }
        public string ApproxLabel { get { return _approxLabel; } set { _approxLabel = string.IsNullOrWhiteSpace(value) ? "APPROX" : value; Invalidate(); } }
        public string PinnedLabel { get { return _pinnedLabel; } set { _pinnedLabel = string.IsNullOrWhiteSpace(value) ? "PINNED" : value; Invalidate(); } }
        public bool Approximate { get { return _approximate; } set { _approximate = value; Invalidate(); } }
        public bool Pinned { get { return _pinned; } set { _pinned = value; Invalidate(); } }
        public bool Selected { get { return _selected; } set { _selected = value; Invalidate(); } }
        public Color TextColor { get { return _textColor; } set { _textColor = value; Invalidate(); } }
        public Color MutedColor { get { return _mutedColor; } set { _mutedColor = value; Invalidate(); } }
        public Color SubtleColor { get { return _subtleColor; } set { _subtleColor = value; Invalidate(); } }
        public Color AccentColor { get { return _accentColor; } set { _accentColor = value; Invalidate(); } }
        public Color AmberColor { get { return _amberColor; } set { _amberColor = value; Invalidate(); } }
        public Color AmberSoft { get { return _amberSoft; } set { _amberSoft = value; Invalidate(); } }
        public Color PinnedSoft { get { return _pinnedSoft; } set { _pinnedSoft = value; Invalidate(); } }
        public Color HoverBorderColor { get { return _hoverBorderColor; } set { _hoverBorderColor = value; Invalidate(); } }

        public StudioSnapshotRow()
        {
            Cursor = Cursors.Hand;
            CornerRadius = 10;
            Padding = new Padding(1);
            // One tab stop for the list: the selected row. Up/Down/Home/End
            // move within the list without forcing a tab through every
            // snapshot in a long history.
            SetStyle(ControlStyles.Selectable, true);
            TabStop = false;
            AccessibleRole = AccessibleRole.ListItem;
        }

        private void MoveFocusBy(int delta)
        {
            Control parent = Parent;
            if (parent == null) return;
            List<StudioSnapshotRow> rows = new List<StudioSnapshotRow>();
            foreach (Control child in parent.Controls)
            {
                StudioSnapshotRow row = child as StudioSnapshotRow;
                if (row != null && row.Visible) rows.Add(row);
            }
            int index = rows.IndexOf(this);
            if (index < 0 || rows.Count == 0) return;
            int next = Math.Max(0, Math.Min(rows.Count - 1, index + delta));
            if (next == index) return;
            rows[next].Focus();
            rows[next].OnClick(EventArgs.Empty);
        }

        private void MoveFocusToEdge(bool last)
        {
            Control parent = Parent;
            if (parent == null) return;
            List<StudioSnapshotRow> rows = new List<StudioSnapshotRow>();
            foreach (Control child in parent.Controls)
            {
                StudioSnapshotRow row = child as StudioSnapshotRow;
                if (row != null && row.Visible) rows.Add(row);
            }
            if (rows.Count == 0) return;
            StudioSnapshotRow target = last ? rows[rows.Count - 1] : rows[0];
            target.Focus();
            target.OnClick(EventArgs.Empty);
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
            {
                OnClick(EventArgs.Empty);
                e.Handled = true;
                return;
            }
            if (e.KeyCode == Keys.Down) { MoveFocusBy(1); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Up) { MoveFocusBy(-1); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.Home) { MoveFocusToEdge(false); e.Handled = true; e.SuppressKeyPress = true; return; }
            if (e.KeyCode == Keys.End) { MoveFocusToEdge(true); e.Handled = true; e.SuppressKeyPress = true; return; }
            base.OnKeyDown(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            int textWidth = Math.Max(80, Width - 120);
            TextRenderer.DrawText(e.Graphics, _timeText, TimeFont, new Rectangle(14, 8, textWidth, 18), _textColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, _metaText, MetaFont, new Rectangle(14, 27, textWidth, 16), _mutedColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, _ageText, MetaFont, new Rectangle(14, 44, 200, 16), _subtleColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (_approximate)
            {
                int approxWidth = Math.Max(58, TextRenderer.MeasureText(_approxLabel, MetaFont, new Size(int.MaxValue, 18), TextFormatFlags.NoPadding).Width + 12);
                Rectangle badge = new Rectangle(Math.Max(82, Width - 44 - approxWidth), 8, approxWidth, 18);
                Draw.FillRoundRect(e.Graphics, badge, 5, _amberSoft);
                TextRenderer.DrawText(e.Graphics, _approxLabel, MetaFont, badge, _amberColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            if (_pinned)
            {
                int pinnedWidth = Math.Max(60, TextRenderer.MeasureText(_pinnedLabel, MetaFont, new Size(int.MaxValue, 18), TextFormatFlags.NoPadding).Width + 12);
                Rectangle badge = new Rectangle(Math.Max(82, Width - 36 - pinnedWidth), 43, pinnedWidth, 18);
                Draw.FillRoundRect(e.Graphics, badge, 5, _pinnedSoft);
                TextRenderer.DrawText(e.Graphics, _pinnedLabel, MetaFont, badge, _accentColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            }
            Rectangle chevron = new Rectangle(Width - 34, 22, 20, 20);
            TextRenderer.DrawText(e.Graphics, "\uE76C", GlyphFont, chevron, _subtleColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (_hoverAmount > 0.01 && !_selected)
            {
                Color hoverColor = Draw.Blend(BorderColor, _hoverBorderColor, _hoverAmount);
                using (Pen hover = new Pen(hoverColor))
                using (GraphicsPath path = Draw.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
                {
                    e.Graphics.DrawPath(hover, path);
                }
            }
            if (_selected)
            {
                using (Pen accent = new Pen(_accentColor, 1.5f))
                {
                    using (GraphicsPath path = Draw.RoundRect(new Rectangle(0, 0, Width - 1, Height - 1), CornerRadius))
                    {
                        e.Graphics.DrawPath(accent, path);
                    }
                }
            }
            if (Focused)
            {
                ControlPaint.DrawFocusRectangle(e.Graphics, new Rectangle(5, 5, Width - 10, Height - 10), _textColor, Color.Transparent);
            }
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; StartHoverAnimation(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; StartHoverAnimation(); base.OnMouseLeave(e); }

        private void StartHoverAnimation()
        {
            if (IsDisposed || Disposing) return;
            if (_hoverTimer == null)
            {
                _hoverTimer = new System.Windows.Forms.Timer();
                _hoverTimer.Interval = 15;
                _hoverTimer.Tick += delegate
                {
                    double target = _hover ? 1.0 : 0.0;
                    double delta = target - _hoverAmount;
                    if (Math.Abs(delta) <= 0.02)
                    {
                        _hoverAmount = target;
                        _hoverTimer.Stop();
                    }
                    else
                    {
                        _hoverAmount += delta * 0.42;
                    }
                    Invalidate();
                };
            }
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _hoverTimer != null)
            {
                _hoverTimer.Stop();
                _hoverTimer.Dispose();
                _hoverTimer = null;
            }
            base.Dispose(disposing);
        }
    }

    public class StudioButton : Button
    {
        private bool _hover;
        private bool _pressed;
        private double _hoverAmount;
        private System.Windows.Forms.Timer _hoverTimer;
        private Color _fillColor = Color.FromArgb(94, 92, 230);
        private Color _gradientEndColor = Color.FromArgb(51, 181, 229);
        private Color _hoverColor = Color.FromArgb(110, 108, 245);
        private Color _pressedColor = Color.FromArgb(76, 74, 200);
        private Color _outlineColor = Color.Empty;
        private Color _textColor = Color.White;
        private Color _disabledFillColor = Color.FromArgb(44, 52, 65);
        private Color _disabledTextColor = Color.FromArgb(131, 143, 160);
        private int _cornerRadius = 10;

        public Color FillColor { get { return _fillColor; } set { _fillColor = value; Invalidate(); } }
        public Color GradientEndColor { get { return _gradientEndColor; } set { _gradientEndColor = value; Invalidate(); } }
        public Color HoverColor { get { return _hoverColor; } set { _hoverColor = value; Invalidate(); } }
        public Color PressedColor { get { return _pressedColor; } set { _pressedColor = value; Invalidate(); } }
        public Color OutlineColor { get { return _outlineColor; } set { _outlineColor = value; Invalidate(); } }
        public Color TextColor { get { return _textColor; } set { _textColor = value; Invalidate(); } }
        public Color DisabledFillColor { get { return _disabledFillColor; } set { _disabledFillColor = value; Invalidate(); } }
        public Color DisabledTextColor { get { return _disabledTextColor; } set { _disabledTextColor = value; Invalidate(); } }
        public int CornerRadius { get { return _cornerRadius; } set { _cornerRadius = value; Invalidate(); } }
        public string Glyph { get; set; }
        public float GlyphSize { get; set; }

        public StudioButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI Semibold", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            UseVisualStyleBackColor = false;
            ForeColor = Color.White;
            Glyph = "";
            GlyphSize = 12f;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(8, 12, 18);
            e.Graphics.Clear(canvas);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = Draw.Blend(_fillColor, _hoverColor, _hoverAmount);
            if (!Enabled) fill = _disabledFillColor;
            else if (_pressed) fill = _pressedColor;
            using (GraphicsPath path = Draw.RoundRect(rect, _cornerRadius))
            {
                if (Enabled && !_gradientEndColor.IsEmpty && _gradientEndColor != _fillColor)
                {
                    using (LinearGradientBrush brush = new LinearGradientBrush(rect, fill, _gradientEndColor, 0f))
                    {
                        e.Graphics.FillPath(brush, path);
                    }
                }
                else
                {
                    using (SolidBrush brush = new SolidBrush(fill))
                    {
                        e.Graphics.FillPath(brush, path);
                    }
                }
                if (!_outlineColor.IsEmpty)
                {
                    using (Pen pen = new Pen(_outlineColor))
                    {
                        e.Graphics.DrawPath(pen, path);
                    }
                }
            }

            Color text = Enabled ? _textColor : _disabledTextColor;
            int left = 0;
            int pressOffset = _pressed && Enabled ? 1 : 0;
            if (!String.IsNullOrEmpty(Glyph))
            {
                using (Font glyphFont = new Font("Segoe MDL2 Assets", GlyphSize, FontStyle.Regular, GraphicsUnit.Point))
                {
                    Rectangle glyphRect = new Rectangle(14, pressOffset, 20, Height);
                    TextRenderer.DrawText(e.Graphics, Glyph, glyphFont, glyphRect, text, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                }
                left = 34;
            }
            Rectangle textRect = new Rectangle(left, pressOffset, Width - left - 6, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, textRect, text, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (Focused) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(rect, -4, -4), text, fill);
        }

        private void StartHoverAnimation()
        {
            if (IsDisposed || Disposing) return;
            if (_hoverTimer == null)
            {
                _hoverTimer = new System.Windows.Forms.Timer();
                _hoverTimer.Interval = 15;
                _hoverTimer.Tick += delegate
                {
                    double target = _hover ? 1.0 : 0.0;
                    double delta = target - _hoverAmount;
                    if (Math.Abs(delta) <= 0.02)
                    {
                        _hoverAmount = target;
                        _hoverTimer.Stop();
                    }
                    else
                    {
                        _hoverAmount += delta * 0.42;
                    }
                    Invalidate();
                };
            }
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; StartHoverAnimation(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; StartHoverAnimation(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { if (!Enabled) { _hover = false; _pressed = false; _hoverAmount = 0; } Invalidate(); base.OnEnabledChanged(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _hoverTimer != null)
            {
                _hoverTimer.Stop();
                _hoverTimer.Dispose();
                _hoverTimer = null;
            }
            base.Dispose(disposing);
        }
    }

    public class StudioNavButton : Button
    {
        private bool _hover;
        private double _hoverAmount;
        private System.Windows.Forms.Timer _hoverTimer;
        private bool _selected;
        private Color _selectedFill = Color.FromArgb(27, 38, 54);
        private Color _hoverFill = Color.FromArgb(20, 29, 42);
        private Color _accentColor = Color.FromArgb(108, 99, 255);
        private Color _textColor = Color.FromArgb(151, 164, 181);
        private Color _selectedTextColor = Color.FromArgb(238, 244, 252);

        public string Glyph { get; set; }
        public bool Selected { get { return _selected; } set { _selected = value; Invalidate(); } }
        public Color SelectedFill { get { return _selectedFill; } set { _selectedFill = value; Invalidate(); } }
        public Color HoverFill { get { return _hoverFill; } set { _hoverFill = value; Invalidate(); } }
        public Color AccentColor { get { return _accentColor; } set { _accentColor = value; Invalidate(); } }
        public Color TextColor { get { return _textColor; } set { _textColor = value; Invalidate(); } }
        public Color SelectedTextColor { get { return _selectedTextColor; } set { _selectedTextColor = value; Invalidate(); } }

        public StudioNavButton()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            Cursor = Cursors.Hand;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
            UseVisualStyleBackColor = false;
            Glyph = "";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(11, 16, 24);
            e.Graphics.Clear(canvas);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = _selected ? _selectedFill : Color.Empty;
            if (!_selected && _hoverAmount > 0.01)
            {
                fill = Color.FromArgb((int)Math.Round(255 * _hoverAmount), _hoverFill);
            }
            if (!fill.IsEmpty)
            {
                using (GraphicsPath path = Draw.RoundRect(rect, 9))
                using (SolidBrush brush = new SolidBrush(fill))
                {
                    e.Graphics.FillPath(brush, path);
                }
            }
            if (_selected)
            {
                using (SolidBrush accent = new SolidBrush(_accentColor))
                {
                    e.Graphics.FillRectangle(accent, 0, 9, 3, Height - 18);
                }
            }
            Color textColor = _selected ? _selectedTextColor : _textColor;
            if (!String.IsNullOrEmpty(Glyph))
            {
                using (Font glyphFont = new Font("Segoe MDL2 Assets", 12f, FontStyle.Regular, GraphicsUnit.Point))
                {
                    Rectangle glyphRect = new Rectangle(15, 0, 22, Height);
                    TextRenderer.DrawText(e.Graphics, Glyph, glyphFont, glyphRect, textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPadding);
                }
            }
            Rectangle textRect = new Rectangle(46, 0, Width - 52, Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, textRect, textColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
            if (Focused)
            {
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -3, -3), textColor, canvas);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        private void StartHoverAnimation()
        {
            if (IsDisposed || Disposing) return;
            if (_hoverTimer == null)
            {
                _hoverTimer = new System.Windows.Forms.Timer();
                _hoverTimer.Interval = 15;
                _hoverTimer.Tick += delegate
                {
                    double target = _hover ? 1.0 : 0.0;
                    double delta = target - _hoverAmount;
                    if (Math.Abs(delta) <= 0.02)
                    {
                        _hoverAmount = target;
                        _hoverTimer.Stop();
                    }
                    else
                    {
                        _hoverAmount += delta * 0.42;
                    }
                    Invalidate();
                };
            }
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; StartHoverAnimation(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; StartHoverAnimation(); base.OnMouseLeave(e); }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _hoverTimer != null)
            {
                _hoverTimer.Stop();
                _hoverTimer.Dispose();
                _hoverTimer = null;
            }
            base.Dispose(disposing);
        }
    }

    public class StudioToggle : CheckBox
    {
        private Color _onColor = Color.FromArgb(94, 92, 230);
        private Color _offColor = Color.FromArgb(45, 55, 70);
        private Color _thumbColor = Color.White;
        private Color _focusColor = Color.FromArgb(238, 244, 252);
        // 0 = off, 1 = on. The thumb slides between the two over ~135 ms so a
        // settings switch reads as a state change, not a jump cut.
        private double _thumbPosition;
        private bool _thumbReady;
        private System.Windows.Forms.Timer _thumbTimer;

        public Color OnColor { get { return _onColor; } set { _onColor = value; Invalidate(); } }
        public Color OffColor { get { return _offColor; } set { _offColor = value; Invalidate(); } }
        public Color ThumbColor { get { return _thumbColor; } set { _thumbColor = value; Invalidate(); } }
        public Color FocusColor { get { return _focusColor; } set { _focusColor = value; Invalidate(); } }

        // Keep the focus cue inside the client area. Inflating the track pushed
        // it outside the 46x26 control, so nothing was visible.
        public Rectangle FocusCueBounds
        {
            get { return new Rectangle(0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1)); }
        }

        // Kept separate so the audit can prove the cue actually paints pixels
        // inside the control instead of trusting a source string.
        public void DrawFocusCue(Graphics graphics, Color canvas)
        {
            if (graphics == null) return;
            ControlPaint.DrawFocusRectangle(graphics, FocusCueBounds, _focusColor, canvas);
        }

        public StudioToggle()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            AutoSize = false;
            Size = new Size(46, 26);
            Cursor = Cursors.Hand;
            Text = "";
            BackColor = Color.Transparent;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(18, 25, 36);
            e.Graphics.Clear(canvas);
            int height = Math.Min(24, Height - 2);
            int width = Math.Min(44, Width - 2);
            Rectangle track = new Rectangle((Width - width) / 2, (Height - height) / 2, width, height);
            using (GraphicsPath path = Draw.RoundRect(track, height / 2))
            using (SolidBrush brush = new SolidBrush(Checked ? _onColor : _offColor))
            {
                e.Graphics.FillPath(brush, path);
            }
            int thumbSize = height - 6;
            int travel = track.Width - thumbSize - 6;
            int thumbX = track.Left + 3 + (int)Math.Round(travel * _thumbPosition);
            using (SolidBrush thumb = new SolidBrush(_thumbColor))
            {
                e.Graphics.FillEllipse(thumb, thumbX, track.Top + 3, thumbSize, thumbSize);
            }
            // UserPaint hides the stock CheckBox focus cue. Draw our own so a
            // keyboard user can see which switch will toggle with Space.
            if (Focused)
            {
                DrawFocusCue(e.Graphics, canvas);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            // A toggle is usually built with Checked already set. Snap to that
            // state instead of animating every switch on the page at startup.
            _thumbPosition = Checked ? 1.0 : 0.0;
            _thumbReady = true;
            Invalidate();
        }

        protected override void OnCheckedChanged(EventArgs e)
        {
            base.OnCheckedChanged(e);
            if (_thumbReady) { StartThumbAnimation(); }
            else { _thumbPosition = Checked ? 1.0 : 0.0; Invalidate(); }
        }

        private void StartThumbAnimation()
        {
            if (IsDisposed || Disposing) return;
            if (_thumbTimer == null)
            {
                _thumbTimer = new System.Windows.Forms.Timer();
                _thumbTimer.Interval = 15;
                _thumbTimer.Tick += delegate
                {
                    double target = Checked ? 1.0 : 0.0;
                    double delta = target - _thumbPosition;
                    if (Math.Abs(delta) <= 0.02)
                    {
                        _thumbPosition = target;
                        _thumbTimer.Stop();
                    }
                    else
                    {
                        // Exponential ease-out: most of the travel in the first
                        // two frames, then a soft settle.
                        _thumbPosition += delta * 0.35;
                    }
                    Invalidate();
                };
            }
            _thumbTimer.Stop();
            _thumbTimer.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _thumbTimer != null)
            {
                _thumbTimer.Stop();
                _thumbTimer.Dispose();
                _thumbTimer = null;
            }
            base.Dispose(disposing);
        }
    }

    public class StudioStatCard : StudioCard
    {
        private string _title = "";
        private string _value = "";
        private string _detail = "";
        private string _glyph = "";
        private Color _accentColor = Color.FromArgb(108, 99, 255);
        private Color _titleColor = Color.FromArgb(130, 145, 165);
        private Color _valueColor = Color.FromArgb(238, 244, 252);
        private Color _detailColor = Color.FromArgb(116, 132, 151);
        private Font _titleFont = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);
        private Font _valueFont = new Font("Segoe UI Semibold", 20f, FontStyle.Regular, GraphicsUnit.Point);
        private Font _detailFont = new Font("Segoe UI", 8.5f, FontStyle.Regular, GraphicsUnit.Point);
        private Font _glyphFont = new Font("Segoe MDL2 Assets", 16f, FontStyle.Regular, GraphicsUnit.Point);

        public string Title { get { return _title; } set { _title = value; UpdateAccessibleName(); Invalidate(); } }
        public string Value { get { return _value; } set { _value = value; UpdateAccessibleName(); Invalidate(); } }
        public string Detail { get { return _detail; } set { _detail = value; UpdateAccessibleName(); Invalidate(); } }
        public string Glyph { get { return _glyph; } set { _glyph = value; Invalidate(); } }
        public Color AccentColor { get { return _accentColor; } set { _accentColor = value; Invalidate(); } }
        public Color TitleColor { get { return _titleColor; } set { _titleColor = value; Invalidate(); } }
        public Color ValueColor { get { return _valueColor; } set { _valueColor = value; Invalidate(); } }
        public Color DetailColor { get { return _detailColor; } set { _detailColor = value; Invalidate(); } }

        public StudioStatCard()
        {
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // The card paints its own text, so expose the same words to
            // Narrator instead of showing up as an empty panel.
            AccessibleRole = AccessibleRole.StaticText;
            UpdateAccessibleName();
        }

        private void UpdateAccessibleName()
        {
            string name = _title ?? string.Empty;
            if (!string.IsNullOrEmpty(_value))
            {
                name = string.IsNullOrEmpty(name) ? _value : name + ": " + _value;
            }
            if (!string.IsNullOrEmpty(_detail))
            {
                name = string.IsNullOrEmpty(name) ? _detail : name + ". " + _detail;
            }
            AccessibleName = name;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle iconRect = new Rectangle(18, 17, 36, 36);
            using (GraphicsPath path = Draw.RoundRect(iconRect, 9))
            using (SolidBrush brush = new SolidBrush(Color.FromArgb(30, _accentColor)))
            {
                e.Graphics.FillPath(brush, path);
            }
            TextRenderer.DrawText(e.Graphics, _glyph, _glyphFont, iconRect, _accentColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            // Translated stat labels are longer than the English originals.
            // Wrap the title and detail instead of ellipsizing them, so every
            // language stays fully readable at the minimum window size.
            TextRenderer.DrawText(e.Graphics, _title.ToUpperInvariant(), _titleFont, new Rectangle(58, 6, Width - 70, 30), _titleColor, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            TextRenderer.DrawText(e.Graphics, _value, _valueFont, new Rectangle(60, 34, Width - 72, 34), _valueColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(e.Graphics, _detail, _detailFont, new Rectangle(18, 70, Width - 36, 36), _detailColor, TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _titleFont.Dispose(); _valueFont.Dispose(); _detailFont.Dispose(); _glyphFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    public class StudioRing : Control
    {
        private int _value;
        private Color _trackColor = Color.FromArgb(34, 45, 61);
        private Color _progressColor = Color.FromArgb(108, 99, 255);
        private Color _progressEndColor = Color.FromArgb(51, 181, 229);
        private Color _centerTextColor = Color.FromArgb(238, 244, 252);
        private Color _captionColor = Color.FromArgb(126, 143, 164);
        private string _centerText = "";
        private string _caption = "";
        private int _thickness = 8;
        private Font _centerFont = new Font("Segoe UI Semibold", 18f, FontStyle.Regular, GraphicsUnit.Point);
        private Font _captionFont = new Font("Segoe UI", 8.25f, FontStyle.Regular, GraphicsUnit.Point);

        public int Value { get { return _value; } set { _value = Math.Max(0, Math.Min(100, value)); UpdateAccessibleName(); Invalidate(); } }
        public Color TrackColor { get { return _trackColor; } set { _trackColor = value; Invalidate(); } }
        public Color ProgressColor { get { return _progressColor; } set { _progressColor = value; Invalidate(); } }
        public Color ProgressEndColor { get { return _progressEndColor; } set { _progressEndColor = value; Invalidate(); } }
        public Color CenterTextColor { get { return _centerTextColor; } set { _centerTextColor = value; Invalidate(); } }
        public Color CaptionColor { get { return _captionColor; } set { _captionColor = value; Invalidate(); } }
        public string CenterText { get { return _centerText; } set { _centerText = value; UpdateAccessibleName(); Invalidate(); } }
        public string Caption { get { return _caption; } set { _caption = value; UpdateAccessibleName(); Invalidate(); } }
        public int Thickness { get { return _thickness; } set { _thickness = value; Invalidate(); } }

        public StudioRing()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(130, 130);
            // The score and caption are painted, not child labels.
            AccessibleRole = AccessibleRole.StaticText;
            UpdateAccessibleName();
        }

        private void UpdateAccessibleName()
        {
            string value = string.IsNullOrEmpty(_centerText) ? _value.ToString() : _centerText;
            AccessibleName = string.IsNullOrEmpty(_caption) ? value : _caption + " " + value;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(18, 25, 36);
            e.Graphics.Clear(canvas);
            int size = Math.Min(Width, Height) - _thickness - 4;
            Rectangle rect = new Rectangle((Width - size) / 2, (Height - size) / 2, size, size);
            using (Pen track = new Pen(_trackColor, _thickness))
            {
                track.StartCap = LineCap.Round; track.EndCap = LineCap.Round;
                e.Graphics.DrawArc(track, rect, -90, 360);
            }
            float sweep = 360f * (float)_value / 100f;
            if (sweep > 0)
            {
                using (LinearGradientBrush brush = new LinearGradientBrush(rect, _progressColor, _progressEndColor, 45f))
                using (Pen progress = new Pen(brush, _thickness))
                {
                    progress.StartCap = LineCap.Round; progress.EndCap = LineCap.Round;
                    e.Graphics.DrawArc(progress, rect, -90, sweep);
                }
            }
            TextRenderer.DrawText(e.Graphics, _centerText, _centerFont, rect, _centerTextColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
            if (!String.IsNullOrEmpty(_caption))
            {
                // Long ring captions ("LETZTER SCHNAPPSCHUSS") wrap onto a
                // second line rather than being cut off inside the ring.
                Rectangle captionRect = new Rectangle(rect.Left, rect.Top + (rect.Height / 2) + 16, rect.Width, 30);
                TextRenderer.DrawText(e.Graphics, _caption.ToUpperInvariant(), _captionFont, captionRect, _captionColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { _centerFont.Dispose(); _captionFont.Dispose(); }
            base.Dispose(disposing);
        }
    }

    public class StudioBadge : Control
    {
        private Color _fillColor = Color.FromArgb(29, 45, 38);
        private Color _textColor = Color.FromArgb(83, 221, 151);
        private int _cornerRadius = 8;
        // Translated badge text ("PROTÉGÉ", "انتباه", ...) is often wider than
        // the English original. The badge grows to fit its text instead of
        // letting the text spill over neighbouring controls.
        private const int MaxAutoWidth = 280;
        private int _maxWidth = MaxAutoWidth;
        private Font _font = new Font("Segoe UI Semibold", 8f, FontStyle.Regular, GraphicsUnit.Point);

        public Color FillColor { get { return _fillColor; } set { _fillColor = value; Invalidate(); } }
        public Color TextColor { get { return _textColor; } set { _textColor = value; Invalidate(); } }
        public int CornerRadius { get { return _cornerRadius; } set { _cornerRadius = value; Invalidate(); } }
        public int MaxWidth
        {
            get { return _maxWidth; }
            set { _maxWidth = Math.Max(48, value); FitToText(); }
        }

        public int MeasureWidth(string text)
        {
            if (string.IsNullOrEmpty(text)) return 0;
            try
            {
                Size measured = TextRenderer.MeasureText(text, _font, new Size(int.MaxValue, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                return measured.Width + 18;
            }
            catch { return 0; }
        }

        public StudioBadge()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(90, 24);
            AccessibleRole = AccessibleRole.StaticText;
        }

        protected override void OnTextChanged(EventArgs e)
        {
            base.OnTextChanged(e);
            AccessibleName = Text;
            FitToText();
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            FitToText();
        }

        private void FitToText()
        {
            if (IsDisposed || Disposing) return;
            if (string.IsNullOrEmpty(Text)) return;
            try
            {
                Size measured = TextRenderer.MeasureText(Text, _font, new Size(int.MaxValue, Height), TextFormatFlags.SingleLine | TextFormatFlags.NoPadding);
                int wanted = measured.Width + 18;
                if (wanted > _maxWidth) wanted = _maxWidth;
                if (wanted != Width && Parent != null)
                {
                    // Badges sit at a fixed left edge; growing rightwards keeps
                    // them inside their card in every language.
                    SuspendLayout();
                    Width = wanted;
                    ResumeLayout();
                }
            }
            catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(18, 25, 36);
            e.Graphics.Clear(canvas);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Draw.RoundRect(rect, _cornerRadius))
            using (SolidBrush brush = new SolidBrush(_fillColor))
            {
                e.Graphics.FillPath(brush, path);
            }
            TextRenderer.DrawText(e.Graphics, Text, _font, rect, _textColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _font.Dispose();
            base.Dispose(disposing);
        }
    }

    public class StudioComboBox : ComboBox
    {
        private Color _selectionBackColor = Color.FromArgb(40, 52, 72);
        private Color _borderColor = Color.FromArgb(34, 45, 61);
        private Color _focusColor = Color.FromArgb(108, 99, 255);
        private const int WM_PAINT = 0x000F;
        private const int WM_PRINT = 0x0317;
        private const int WM_PRINTCLIENT = 0x0318;

        public Color SelectionBackColor { get { return _selectionBackColor; } set { _selectionBackColor = value; Invalidate(); } }
        public Color BorderColor { get { return _borderColor; } set { _borderColor = value; Invalidate(); } }
        public Color FocusColor { get { return _focusColor; } set { _focusColor = value; Invalidate(); } }

        public StudioComboBox()
        {
            DrawMode = DrawMode.OwnerDrawFixed;
            FlatStyle = FlatStyle.Flat;
            DropDownStyle = ComboBoxStyle.DropDownList;
            BackColor = Color.FromArgb(18, 25, 36);
            ForeColor = Color.FromArgb(228, 236, 247);
            Font = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            SetStyle(ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == WM_PAINT) PaintClosedState(null);
            else if ((m.Msg == WM_PRINT || m.Msg == WM_PRINTCLIENT) && m.WParam != IntPtr.Zero)
            {
                using (Graphics graphics = Graphics.FromHdc(m.WParam)) PaintClosedState(graphics);
            }
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // A closed combo must not change the selected value while the
            // user is scrolling the page. Open dropdowns keep their list
            // scrolling.
            if (!DroppedDown)
            {
                Control page = Parent;
                while (page != null && !(page is ScrollableControl)) page = page.Parent;
                ScrollableControl scroller = page as ScrollableControl;
                if (scroller != null && StudioSmoothScroll.HandleWheel(scroller, e)) return;
                // No scroll surface below: swallow the notch instead of
                // silently changing a setting.
                HandledMouseEventArgs handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
                return;
            }
            base.OnMouseWheel(e);
        }

        private void PaintClosedState(Graphics target)
        {
            if (!IsHandleCreated || Width <= 0 || Height <= 0) return;
            bool owned = false;
            Graphics graphics = target;
            try
            {
                if (graphics == null)
                {
                    graphics = Graphics.FromHwnd(Handle);
                    owned = true;
                }
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Color canvas = Parent != null ? Parent.BackColor : BackColor;
                graphics.Clear(canvas);
                Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
                Color fillColor = Enabled ? BackColor : SystemColors.Control;
                Color textColor = Enabled ? ForeColor : SystemColors.GrayText;
                using (GraphicsPath path = Draw.RoundRect(rect, 8))
                using (SolidBrush fill = new SolidBrush(fillColor))
                {
                    graphics.FillPath(fill, path);
                    bool focused = Focused && Enabled;
                    Color borderColor = focused ? _focusColor : (Enabled ? _borderColor : SystemColors.ControlDark);
                    Rectangle borderRect = focused ? Rectangle.Inflate(rect, -1, -1) : rect;
                    using (GraphicsPath borderPath = Draw.RoundRect(borderRect, 8))
                    using (Pen border = new Pen(borderColor, focused ? 2f : 1f))
                    {
                        graphics.DrawPath(border, borderPath);
                    }
                }
                string text = SelectedIndex >= 0 ? GetItemText(SelectedItem) : Text;
                Rectangle textRect = new Rectangle(8, 0, Width - 34, Height);
                TextRenderer.DrawText(graphics, text, Font, textRect, textColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                int centerX = Width - 15;
                int centerY = Height / 2;
                using (Pen arrow = new Pen(textColor, 1.4f))
                {
                    arrow.StartCap = LineCap.Round;
                    arrow.EndCap = LineCap.Round;
                    graphics.DrawLine(arrow, centerX - 4, centerY - 2, centerX, centerY + 2);
                    graphics.DrawLine(arrow, centerX, centerY + 2, centerX + 4, centerY - 2);
                }
            }
            catch { }
            finally
            {
                if (owned && graphics != null) graphics.Dispose();
            }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            Color background = (e.State & DrawItemState.Selected) == DrawItemState.Selected ? _selectionBackColor : BackColor;
            using (SolidBrush brush = new SolidBrush(background)) e.Graphics.FillRectangle(brush, e.Bounds);
            TextRenderer.DrawText(e.Graphics, Items[e.Index].ToString(), Font, e.Bounds, ForeColor, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }
    }

    public class StudioSparkline : Control
    {
        private int[] _values = new int[0];
        private Color _lineColor = Color.FromArgb(108, 99, 255);
        private Color _fillColor = Color.FromArgb(35, 45, 95);

        public int[] Values { get { return _values; } set { _values = value ?? new int[0]; Invalidate(); } }
        public Color LineColor { get { return _lineColor; } set { _lineColor = value; Invalidate(); } }
        public Color FillColor { get { return _fillColor; } set { _fillColor = value; Invalidate(); } }

        public StudioSparkline()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            // Decorative trend line: give it a stable description instead of
            // letting Narrator announce a nameless custom control.
            AccessibleRole = AccessibleRole.Graphic;
            AccessibleName = "Snapshot size trend";
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(18, 25, 36);
            e.Graphics.Clear(canvas);
            if (_values == null || _values.Length < 2) return;
            int max = 1;
            foreach (int value in _values) if (value > max) max = value;
            List<PointF> points = new List<PointF>();
            float step = (float)(Width - 4) / (_values.Length - 1);
            for (int i = 0; i < _values.Length; i++)
            {
                float x = 2 + step * i;
                float y = Height - 4 - ((float)_values[i] / max) * (Height - 10);
                points.Add(new PointF(x, y));
            }
            using (GraphicsPath area = new GraphicsPath())
            {
                area.AddLines(points.ToArray());
                area.AddLine(points[points.Count - 1].X, Height - 2, points[0].X, Height - 2);
                area.CloseFigure();
                using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(0, 0, Width, Height), _fillColor, Color.FromArgb(10, _fillColor), 90f))
                {
                    e.Graphics.FillPath(brush, area);
                }
            }
            using (Pen pen = new Pen(_lineColor, 2f))
            {
                pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                e.Graphics.DrawLines(pen, points.ToArray());
            }
        }
    }

    public class StudioProgress : Control
    {
        private int _value;
        private Color _trackColor = Color.FromArgb(34, 45, 61);
        private Color _progressColor = Color.FromArgb(108, 99, 255);
        private Color _progressEndColor = Color.FromArgb(51, 181, 229);
        private int _cornerRadius = 4;

        public int Value { get { return _value; } set { _value = Math.Max(0, Math.Min(100, value)); UpdateAccessibleName(); Invalidate(); } }
        public Color TrackColor { get { return _trackColor; } set { _trackColor = value; Invalidate(); } }
        public Color ProgressColor { get { return _progressColor; } set { _progressColor = value; Invalidate(); } }
        public Color ProgressEndColor { get { return _progressEndColor; } set { _progressEndColor = value; Invalidate(); } }
        public int CornerRadius { get { return _cornerRadius; } set { _cornerRadius = value; Invalidate(); } }

        public StudioProgress()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.UserPaint | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
            Size = new Size(200, 8);
            AccessibleRole = AccessibleRole.ProgressBar;
            UpdateAccessibleName();
        }

        private void UpdateAccessibleName()
        {
            AccessibleName = string.Format("Progress {0} percent", _value);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : Color.FromArgb(18, 25, 36);
            e.Graphics.Clear(canvas);
            Rectangle track = new Rectangle(0, (Height - 8) / 2, Width - 1, 7);
            if (track.Width <= 0) return;
            using (GraphicsPath path = Draw.RoundRect(track, _cornerRadius))
            using (SolidBrush brush = new SolidBrush(_trackColor))
            {
                e.Graphics.FillPath(brush, path);
            }
            int filled = (int)Math.Round(track.Width * (double)_value / 100.0);
            if (filled <= 0) return;
            Rectangle fill = new Rectangle(track.X, track.Y, filled, track.Height);
            if (fill.Width > track.Width) fill.Width = track.Width;
            using (GraphicsPath path = Draw.RoundRect(fill, _cornerRadius))
            using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, track.Width), Math.Max(1, track.Height)), _progressColor, _progressEndColor, 0f))
            {
                e.Graphics.FillPath(brush, path);
            }
        }
    }

    public class StudioNumberBox : Control
    {
        private decimal _value;
        private decimal _minimum;
        private decimal _maximum = 100;
        private decimal _increment = 1;
        private TextBox _edit;
        private bool _suppressText;
        private bool _hoverUp;
        private bool _hoverDown;
        private bool _pressedUp;
        private bool _pressedDown;
        private int _repeatDirection;
        private DateTime _repeatStarted;
        private System.Windows.Forms.Timer _repeatTimer;
        private const int StepperWidth = 24;

        private Color _fillColor = Color.FromArgb(14, 20, 30);
        private Color _borderColor = Color.FromArgb(34, 45, 61);
        private Color _focusBorderColor = Color.FromArgb(108, 99, 255);
        private Color _textColor = Color.FromArgb(238, 244, 252);
        private Color _chevronColor = Color.FromArgb(130, 145, 165);
        private Color _hoverFill = Color.FromArgb(26, 36, 51);
        private Color _pressedFill = Color.FromArgb(40, 52, 72);
        private Color _disabledFillColor = Color.FromArgb(44, 52, 65);
        private Color _disabledTextColor = Color.FromArgb(131, 143, 160);

        public event EventHandler ValueChanged;

        public decimal Value
        {
            get { return _value; }
            set
            {
                decimal next = Clamp(value);
                if (next == _value)
                {
                    SyncEditText();
                    return;
                }
                _value = next;
                SyncEditText();
                Invalidate();
                OnValueChanged(EventArgs.Empty);
            }
        }

        public decimal Minimum { get { return _minimum; } set { _minimum = value; if (_value < _minimum) { Value = _minimum; } } }
        public decimal Maximum { get { return _maximum; } set { _maximum = value; if (_value > _maximum) { Value = _maximum; } } }
        public decimal Increment { get { return _increment; } set { _increment = value <= 0 ? 1 : value; } }

        public Color FillColor { get { return _fillColor; } set { _fillColor = value; if (_edit != null) { _edit.BackColor = value; } Invalidate(); } }
        public Color BorderColor { get { return _borderColor; } set { _borderColor = value; Invalidate(); } }
        public Color FocusBorderColor { get { return _focusBorderColor; } set { _focusBorderColor = value; Invalidate(); } }
        public Color TextColor { get { return _textColor; } set { _textColor = value; if (_edit != null) { _edit.ForeColor = value; } Invalidate(); } }
        public Color ChevronColor { get { return _chevronColor; } set { _chevronColor = value; Invalidate(); } }
        public Color HoverFillColor { get { return _hoverFill; } set { _hoverFill = value; Invalidate(); } }
        public Color PressedFillColor { get { return _pressedFill; } set { _pressedFill = value; Invalidate(); } }
        public Color DisabledFillColor { get { return _disabledFillColor; } set { _disabledFillColor = value; Invalidate(); } }
        public Color DisabledTextColor { get { return _disabledTextColor; } set { _disabledTextColor = value; Invalidate(); } }

        public StudioNumberBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            Size = new Size(84, 30);
            TabStop = true;
            AccessibleRole = AccessibleRole.SpinButton;
            BackColor = _fillColor;
            _edit = new StudioWheelTextBox();
            ((StudioWheelTextBox)_edit).WheelHandler = delegate(int delta) { return ForwardWheelDelta(delta); };
            _edit.BorderStyle = BorderStyle.None;
            _edit.Multiline = true;
            _edit.WordWrap = false;
            _edit.ScrollBars = ScrollBars.None;
            _edit.AcceptsReturn = false;
            _edit.ShortcutsEnabled = true;
            _edit.TabStop = false;
            _edit.BackColor = _fillColor;
            _edit.ForeColor = _textColor;
            _edit.Text = "0";
            _edit.KeyDown += EditKeyDown;
            _edit.KeyPress += EditKeyPress;
            _edit.TextChanged += EditTextChanged;
            _edit.LostFocus += EditLostFocus;
            _edit.GotFocus += EditFocusChanged;
            _edit.LostFocus += EditFocusChanged;
            _edit.MouseWheel += EditMouseWheel;
            Controls.Add(_edit);
        }

        private bool ForwardWheel(MouseEventArgs e)
        {
            if (ForwardWheelDelta(e.Delta))
            {
                HandledMouseEventArgs handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
                return true;
            }
            return false;
        }

        private bool ForwardWheelDelta(int delta)
        {
            Control page = Parent;
            while (page != null)
            {
                ScrollableControl scroller = page as ScrollableControl;
                if (scroller != null && StudioSmoothScroll.ScrollBy(scroller, delta)) return true;
                page = page.Parent;
            }
            return false;
        }

        private void EditMouseWheel(object sender, MouseEventArgs e)
        {
            ForwardWheel(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (ForwardWheel(e)) return;
            base.OnMouseWheel(e);
        }

        private decimal Clamp(decimal value)
        {
            if (value < _minimum) return _minimum;
            if (value > _maximum) return _maximum;
            return value;
        }

        private void SyncEditText()
        {
            if (_edit == null) return;
            string text = _value.ToString("0", System.Globalization.CultureInfo.CurrentCulture);
            if (_edit.Text == text) return;
            _suppressText = true;
            try { _edit.Text = text; } finally { _suppressText = false; }
        }

        private void OnValueChanged(EventArgs e)
        {
            EventHandler handler = ValueChanged;
            if (handler != null) handler(this, e);
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (_edit != null) { _edit.Font = Font; LayoutEdit(); }
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            LayoutEdit();
        }

        private void LayoutEdit()
        {
            if (_edit == null) return;
            int textHeight = Math.Max(16, Math.Min(22, Height - 8));
            int editWidth = Math.Max(12, Width - StepperWidth - 12);
            _edit.SetBounds(10, (Height - textHeight) / 2, editWidth, textHeight);
        }

        private int ZoneAt(Point point)
        {
            if (point.X < Width - StepperWidth) return 0;
            return point.Y < Height / 2 ? 1 : -1;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Color canvas = Parent != null ? Parent.BackColor : BackColor;
            e.Graphics.Clear(canvas);
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            Color fill = Enabled ? _fillColor : _disabledFillColor;
            using (GraphicsPath path = Draw.RoundRect(rect, 8))
            using (SolidBrush brush = new SolidBrush(fill))
            {
                e.Graphics.FillPath(brush, path);
            }
            if (Enabled && (_hoverUp || _hoverDown || _pressedUp || _pressedDown))
            {
                int half = Height / 2;
                if (_hoverUp || _pressedUp)
                {
                    Rectangle up = new Rectangle(Width - StepperWidth + 2, 3, StepperWidth - 5, half - 4);
                    using (GraphicsPath path = Draw.RoundRect(up, 5))
                    using (SolidBrush brush = new SolidBrush(_pressedUp ? _pressedFill : _hoverFill))
                    {
                        e.Graphics.FillPath(brush, path);
                    }
                }
                if (_hoverDown || _pressedDown)
                {
                    Rectangle down = new Rectangle(Width - StepperWidth + 2, half + 1, StepperWidth - 5, half - 4);
                    using (GraphicsPath path = Draw.RoundRect(down, 5))
                    using (SolidBrush brush = new SolidBrush(_pressedDown ? _pressedFill : _hoverFill))
                    {
                        e.Graphics.FillPath(brush, path);
                    }
                }
            }
            Color border = !Enabled ? _borderColor : (ContainsFocus ? _focusBorderColor : _borderColor);
            using (GraphicsPath path = Draw.RoundRect(rect, 8))
            using (Pen pen = new Pen(border))
            {
                e.Graphics.DrawPath(pen, path);
            }
            Color glyph = Enabled ? _chevronColor : _disabledTextColor;
            int cx = Width - (StepperWidth / 2) - 1;
            int upY = (Height / 2) - 7;
            int downY = (Height / 2) + 7;
            using (Pen pen = new Pen(glyph, 1.4f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                e.Graphics.DrawLine(pen, cx - 3, upY + 3, cx, upY);
                e.Graphics.DrawLine(pen, cx, upY, cx + 3, upY + 3);
                e.Graphics.DrawLine(pen, cx - 3, downY - 3, cx, downY);
                e.Graphics.DrawLine(pen, cx, downY, cx + 3, downY - 3);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int zone = ZoneAt(e.Location);
            bool up = zone > 0;
            bool down = zone < 0;
            if (up != _hoverUp || down != _hoverDown)
            {
                _hoverUp = up;
                _hoverDown = down;
                Cursor = up || down ? Cursors.Hand : Cursors.IBeam;
                Invalidate();
            }
            base.OnMouseMove(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hoverUp = false;
            _hoverDown = false;
            _pressedUp = false;
            _pressedDown = false;
            StopRepeat();
            Cursor = Cursors.Default;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                int zone = ZoneAt(e.Location);
                if (zone > 0) { _pressedUp = true; Step(1); }
                else if (zone < 0) { _pressedDown = true; Step(-1); }
                if (zone != 0) StartRepeat(zone);
                if (_edit != null && !_edit.Focused) _edit.Focus();
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressedUp = false;
            _pressedDown = false;
            StopRepeat();
            Invalidate();
            base.OnMouseUp(e);
        }

        private void StartRepeat(int direction)
        {
            _repeatDirection = direction;
            _repeatStarted = DateTime.UtcNow;
            if (_repeatTimer == null)
            {
                _repeatTimer = new System.Windows.Forms.Timer();
                _repeatTimer.Interval = 80;
                _repeatTimer.Tick += delegate
                {
                    if ((DateTime.UtcNow - _repeatStarted).TotalMilliseconds < 380) return;
                    Step(_repeatDirection);
                };
            }
            _repeatTimer.Stop();
            _repeatTimer.Start();
        }

        private void StopRepeat()
        {
            _repeatDirection = 0;
            if (_repeatTimer != null) _repeatTimer.Stop();
        }

        protected override void OnGotFocus(EventArgs e)
        {
            base.OnGotFocus(e);
            if (_edit != null && !_edit.Focused) _edit.Focus();
            Invalidate();
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            if (_edit != null) _edit.Enabled = Enabled;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        private void EditFocusChanged(object sender, EventArgs e)
        {
            Invalidate();
        }

        private void EditKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Up) { Step(1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Down) { Step(-1); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.PageUp) { StepBy(10); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.PageDown) { StepBy(-10); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Enter) { CommitEdit(); e.Handled = true; e.SuppressKeyPress = true; }
            else if (e.KeyCode == Keys.Escape) { SyncEditText(); e.Handled = true; e.SuppressKeyPress = true; }
        }

        private void EditKeyPress(object sender, KeyPressEventArgs e)
        {
            if (char.IsControl(e.KeyChar)) return;
            if (char.IsDigit(e.KeyChar)) return;
            if (e.KeyChar == '-' && _minimum < 0 && _edit.SelectionStart == 0) return;
            e.Handled = true;
        }

        private void EditTextChanged(object sender, EventArgs e)
        {
            if (_suppressText) return;
            decimal parsed;
            if (!decimal.TryParse(_edit.Text.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out parsed)) return;
            if (parsed < _minimum || parsed > _maximum) return;
            if (parsed == _value) return;
            _value = parsed;
            Invalidate();
            OnValueChanged(EventArgs.Empty);
        }

        private void EditLostFocus(object sender, EventArgs e)
        {
            if (ContainsFocus) return;
            CommitEdit();
        }

        private void Step(int direction)
        {
            StepBy(direction);
        }

        private void StepBy(int steps)
        {
            CommitEdit();
            Value = Clamp(_value + (steps * _increment));
        }

        private void CommitEdit()
        {
            if (_edit == null) return;
            decimal parsed;
            if (!decimal.TryParse(_edit.Text.Trim(), System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.CurrentCulture, out parsed))
            {
                parsed = _value;
            }
            parsed = Clamp(parsed);
            _suppressText = true;
            try { _edit.Text = parsed.ToString("0", System.Globalization.CultureInfo.CurrentCulture); }
            finally { _suppressText = false; }
            if (parsed != _value)
            {
                _value = parsed;
                OnValueChanged(EventArgs.Empty);
            }
            Invalidate();
        }

        public void Commit()
        {
            CommitEdit();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _repeatTimer != null)
            {
                _repeatTimer.Stop();
                _repeatTimer.Dispose();
                _repeatTimer = null;
            }
            base.Dispose(disposing);
        }
    }

    public static class StudioGuard
    {
        // Side-table markers for event-handler guards. ConditionalWeakTable
        // keeps no strong reference to the control, so disposed snapshot rows
        // are collected instead of accumulating in a global list.
        private sealed class State
        {
            public bool Focus;
            public bool Wheel;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Control, State> States =
            new System.Runtime.CompilerServices.ConditionalWeakTable<Control, State>();

        public static bool MarkFocus(Control control)
        {
            if (control == null) return false;
            State state = States.GetOrCreateValue(control);
            if (state.Focus) return false;
            state.Focus = true;
            return true;
        }

        public static bool MarkWheel(Control control)
        {
            if (control == null) return false;
            State state = States.GetOrCreateValue(control);
            if (state.Wheel) return false;
            state.Wheel = true;
            return true;
        }
    }

    public static class StudioScroll
    {
        public const int NoTarget = int.MinValue;

        public static int GetWheelTargetY(ScrollableControl page, int delta)
        {
            if (page == null) return NoTarget;
            int current = Math.Abs(page.AutoScrollPosition.Y);
            int step = delta > 0 ? -90 : 90;
            return GetScrollTargetY(page, current + step);
        }

        public static int GetScrollTargetY(ScrollableControl page, int target)
        {
            if (page == null) return NoTarget;
            int current = Math.Abs(page.AutoScrollPosition.Y);
            // FlowLayoutPanel keeps AutoScrollMinSize at zero and reports its
            // real content height in DisplayRectangle, so the old maximum was
            // always zero and every wheel notch was a no-op there.
            int content = Math.Max(page.AutoScrollMinSize.Height, page.DisplayRectangle.Height);
            ScrollProperties vertical = page.VerticalScroll;
            if (vertical != null && vertical.Maximum > 0)
            {
                content = Math.Max(content, vertical.Maximum + 1);
            }
            int maximum = Math.Max(0, content - page.ClientSize.Height);
            int next = Math.Max(0, Math.Min(maximum, target));
            return next == current ? NoTarget : next;
        }
    }

    public static class StudioSmoothScroll
    {
        private sealed class State
        {
            public System.Windows.Forms.Timer Timer;
            public int Target;
            public bool Animating;
        }

        private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<ScrollableControl, State> States =
            new System.Runtime.CompilerServices.ConditionalWeakTable<ScrollableControl, State>();

        // Windows Settings > Accessibility > Visual effects > Animation
        // effects. Read each time so changing it takes effect without a
        // restart; the P/Invoke is a few microseconds.
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool SystemParametersInfo(int uiAction, int uiParam, out int pvParam, int fWinIni);

        public static bool AnimationsEnabled
        {
            get
            {
                try
                {
                    int value;
                    if (SystemParametersInfo(0x1042, 0, out value, 0)) return value != 0;
                }
                catch { }
                return true;
            }
        }

        private static int Maximum(ScrollableControl page)
        {
            int content = Math.Max(page.AutoScrollMinSize.Height, page.DisplayRectangle.Height);
            ScrollProperties vertical = page.VerticalScroll;
            if (vertical != null && vertical.Maximum > 0) content = Math.Max(content, vertical.Maximum + 1);
            return Math.Max(0, content - page.ClientSize.Height);
        }

        private static int Clamp(ScrollableControl page, int value)
        {
            return Math.Max(0, Math.Min(Maximum(page), value));
        }

        private static State GetState(ScrollableControl page)
        {
            return States.GetOrCreateValue(page);
        }

        private static void EnsureTimer(ScrollableControl page, State state)
        {
            if (state.Timer != null) return;
            state.Timer = new System.Windows.Forms.Timer();
            state.Timer.Interval = 16;
            state.Timer.Tick += delegate
            {
                try
                {
                    int current = Math.Abs(page.AutoScrollPosition.Y);
                    int remaining = state.Target - current;
                    if (Math.Abs(remaining) <= 1)
                    {
                        if (state.Target != current) page.AutoScrollPosition = new Point(0, state.Target);
                        state.Animating = false;
                        state.Timer.Stop();
                        return;
                    }
                    int step = (int)Math.Round(remaining * 0.34);
                    if (step == 0) step = Math.Sign(remaining);
                    int next = Clamp(page, current + step);
                    page.AutoScrollPosition = new Point(0, next);
                }
                catch
                {
                    state.Animating = false;
                    state.Timer.Stop();
                }
            };
        }

        public static bool ScrollBy(ScrollableControl page, int delta)
        {
            if (page == null || delta == 0) return false;
            int current = Math.Abs(page.AutoScrollPosition.Y);
            State state = GetState(page);
            int baseTarget = state.Animating ? state.Target : current;
            int step = (int)Math.Round((-delta / 120.0) * 90.0);
            if (step == 0) step = Math.Sign(delta);
            int target = Clamp(page, baseTarget + step);
            // Do not let a fast trackpad run the animation more than one
            // viewport ahead of the finger; otherwise the surface feels
            // rubbery and lags behind the gesture.
            int lead = Math.Max(120, page.ClientSize.Height);
            if (target > current + lead) target = current + lead;
            if (target < current - lead) target = current - lead;
            if (target == baseTarget) return false;
            if (!AnimationsEnabled || Maximum(page) == 0)
            {
                if (target == current) return false;
                page.AutoScrollPosition = new Point(0, target);
                return true;
            }
            state.Target = target;
            state.Animating = true;
            EnsureTimer(page, state);
            state.Timer.Stop();
            state.Timer.Start();
            return true;
        }

        public static bool ScrollTo(ScrollableControl page, int target)
        {
            if (page == null) return false;
            int current = Math.Abs(page.AutoScrollPosition.Y);
            int clamped = Clamp(page, target);
            if (clamped == current)
            {
                Stop(page);
                return false;
            }
            if (!AnimationsEnabled)
            {
                page.AutoScrollPosition = new Point(0, clamped);
                return true;
            }
            State state = GetState(page);
            state.Target = clamped;
            state.Animating = true;
            EnsureTimer(page, state);
            state.Timer.Stop();
            state.Timer.Start();
            return true;
        }

        public static void Stop(ScrollableControl page)
        {
            if (page == null) return;
            State state;
            if (States.TryGetValue(page, out state) && state.Timer != null)
            {
                state.Animating = false;
                state.Timer.Stop();
            }
        }

        public static void Release(ScrollableControl page)
        {
            if (page == null) return;
            State state;
            if (States.TryGetValue(page, out state) && state.Timer != null)
            {
                state.Animating = false;
                try { state.Timer.Stop(); state.Timer.Dispose(); } catch { }
                state.Timer = null;
            }
        }

        public static bool HandleWheel(ScrollableControl page, MouseEventArgs e)
        {
            if (page == null || e == null) return false;
            if (!ScrollBy(page, e.Delta)) return false;
            HandledMouseEventArgs handled = e as HandledMouseEventArgs;
            if (handled != null) handled.Handled = true;
            return true;
        }
    }

    public class StudioSmoothPanel : Panel
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (StudioSmoothScroll.HandleWheel(this, e)) return;
            base.OnMouseWheel(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StudioSmoothScroll.Release(this);
            base.Dispose(disposing);
        }
    }

    // A TextBox that lets its owner claim the wheel before the native edit
    // consumes it. StudioNumberBox uses a multiline edit only for vertical
    // centring, but a multiline edit handles WM_MOUSEWHEEL itself and never
    // raises WinForms' MouseWheel event, which trapped the page scroll.
    internal sealed class StudioWheelTextBox : TextBox
    {
        public Func<int, bool> WheelHandler;

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x020A && WheelHandler != null)
            {
                int delta = (short)((m.WParam.ToInt64() >> 16) & 0xFFFF);
                if (WheelHandler(delta)) return;
            }
            base.WndProc(ref m);
        }
    }

    public class StudioSmoothListBox : ListBox
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int visible = Math.Max(1, ClientSize.Height / Math.Max(1, ItemHeight));
            int first = TopIndex;
            bool atTop = first <= 0;
            bool atBottom = first + visible >= Items.Count;
            bool canMove = (e.Delta > 0 && !atTop) || (e.Delta < 0 && !atBottom);
            if (!canMove)
            {
                // At the end of the list, continue the gesture on the page
                // instead of trapping the wheel in the control.
                Control page = Parent;
                while (page != null)
                {
                    ScrollableControl scroller = page as ScrollableControl;
                    if (scroller != null && StudioSmoothScroll.HandleWheel(scroller, e)) return;
                    page = page.Parent;
                }
            }
            base.OnMouseWheel(e);
        }
    }

    public class StudioSmoothFlowPanel : FlowLayoutPanel
    {
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            if (StudioSmoothScroll.HandleWheel(this, e)) return;
            base.OnMouseWheel(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) StudioSmoothScroll.Release(this);
            base.Dispose(disposing);
        }
    }

    public static class StudioNative
    {
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        public static void SetDarkTitleBar(IntPtr handle, bool dark)
        {
            if (handle == IntPtr.Zero) return;
            try
            {
                int value = dark ? 1 : 0;
                // DWMWA_USE_IMMERSIVE_DARK_MODE is 20 on current Windows and
                // 19 on the first 1809 builds. Windows' "Show accent colour on
                // title bars" setting still wins where it is enabled.
                if (DwmSetWindowAttribute(handle, 20, ref value, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref value, sizeof(int));
                }
            }
            catch { }
        }

        private const int EM_GETFIRSTVISIBLELINE = 0xCE;
        private const int EM_GETLINECOUNT = 0xBA;
        private const int EM_LINESCROLL = 0xB6;

        // Assigning TextBox.Text resets the scroll position. Diagnostics
        // refresh the activity log on every check, so remember where the user
        // was reading and restore it.
        public static int GetFirstVisibleLine(TextBoxBase box)
        {
            if (box == null || !box.IsHandleCreated) return 0;
            try { return SendMessage(box.Handle, EM_GETFIRSTVISIBLELINE, IntPtr.Zero, IntPtr.Zero).ToInt32(); }
            catch { return 0; }
        }

        public static int GetLineCount(TextBoxBase box)
        {
            if (box == null || !box.IsHandleCreated) return 0;
            try { return SendMessage(box.Handle, EM_GETLINECOUNT, IntPtr.Zero, IntPtr.Zero).ToInt32(); }
            catch { return 0; }
        }

        public static void ScrollToLine(TextBoxBase box, int line)
        {
            if (box == null || !box.IsHandleCreated || line <= 0) return;
            try { SendMessage(box.Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(line)); }
            catch { }
        }

        public static void ScrollToBottom(TextBoxBase box)
        {
            if (box == null || !box.IsHandleCreated) return;
            try { SendMessage(box.Handle, EM_LINESCROLL, IntPtr.Zero, new IntPtr(30000)); }
            catch { }
        }

        // Classic WinForms scrollbars are non-client chrome and ignore BackColor.
        // On Windows 10/11 the Explorer scrollbar theme has a dark variant, so a
        // dark theme can ask for it instead of shipping white scrollbars.
        public static void ThemeScrollbars(Control root, bool dark)
        {
            if (root == null) return;
            ThemeOne(root, dark);
            foreach (Control child in root.Controls)
            {
                ThemeScrollbars(child, dark);
            }
        }

        private static void ThemeOne(Control control, bool dark)
        {
            if (control == null || !control.IsHandleCreated) return;
            bool hasScrollbar = control is ListBox || control is TreeView || control is ListView;
            ScrollableControl scroller = control as ScrollableControl;
            if (scroller != null && !(control is TextBoxBase))
            {
                // Do not P/Invoke every card and page on every layout: only
                // controls that actually show a scrollbar need the theme.
                if (!scroller.AutoScroll) return;
                bool visible = (scroller.VerticalScroll != null && scroller.VerticalScroll.Visible)
                    || (scroller.HorizontalScroll != null && scroller.HorizontalScroll.Visible);
                if (!visible) return;
                hasScrollbar = true;
            }
            // A themed single-line TextBox lets the native edit theme repaint
            // its background (a neutral grey) and overrides the palette. Only
            // multiline boxes need the dark scrollbar, and there the neutral
            // edit surface is acceptable.
            TextBox textBox = control as TextBox;
            if (textBox != null && textBox.Multiline && textBox.ScrollBars != ScrollBars.None) hasScrollbar = true;
            if (!hasScrollbar) return;
            try
            {
                if (dark) SetWindowTheme(control.Handle, "DarkMode_Explorer", "ScrollBar");
                else SetWindowTheme(control.Handle, null, null);
            }
            catch { }
        }
    }
}
