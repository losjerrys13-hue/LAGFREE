using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LagFree
{
    public static class Theme
    {
        public static readonly Color BgMain = Color.FromArgb(13, 15, 20);        // #0D0F14
        public static readonly Color BgSidebar = Color.FromArgb(18, 21, 30);     // #12151E
        public static readonly Color BgCard = Color.FromArgb(23, 27, 38);        // #171B26
        public static readonly Color BgCardHover = Color.FromArgb(30, 36, 51);   // #1E2433
        public static readonly Color BgInput = Color.FromArgb(16, 19, 28);       // #10131C
        public static readonly Color Border = Color.FromArgb(37, 43, 61);        // #252B3D
        public static readonly Color BorderBright = Color.FromArgb(56, 65, 92);

        public static readonly Color AccentRed = Color.FromArgb(255, 46, 76);    // #FF2E4C
        public static readonly Color AccentRedDark = Color.FromArgb(196, 28, 56);
        public static readonly Color AccentGreen = Color.FromArgb(0, 229, 160);  // #00E5A0
        public static readonly Color AccentGreenDark = Color.FromArgb(0, 168, 118);
        public static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);  // #38BDF8
        public static readonly Color AccentAmber = Color.FromArgb(255, 176, 32); // #FFB020

        public static readonly Color TextPrimary = Color.FromArgb(243, 245, 249);// #F3F5F9
        public static readonly Color TextSecondary = Color.FromArgb(139, 149, 176); // #8B95B0
        public static readonly Color TextMuted = Color.FromArgb(92, 101, 126);   // #5C657E

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        public static void ApplyDarkTitleBar(IntPtr handle)
        {
            try
            {
                int useImmersiveDarkMode = 1;
                if (DwmSetWindowAttribute(handle, 20, ref useImmersiveDarkMode, sizeof(int)) != 0)
                {
                    DwmSetWindowAttribute(handle, 19, ref useImmersiveDarkMode, sizeof(int));
                }
            }
            catch { }
        }

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            int d = radius * 2;
            GraphicsPath path = new GraphicsPath();
            if (radius <= 0 || bounds.Width < d || bounds.Height < d)
            {
                path.AddRectangle(bounds);
                return path;
            }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }

    public class RoundedPanel : Panel
    {
        public int CornerRadius { get; set; }
        public Color FillColor { get; set; }
        public Color BorderColor { get; set; }
        public int BorderWidth { get; set; }

        public RoundedPanel()
        {
            CornerRadius = 10;
            FillColor = Theme.BgCard;
            BorderColor = Theme.Border;
            BorderWidth = 1;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush brush = new SolidBrush(FillColor))
            {
                e.Graphics.FillPath(brush, path);
                if (BorderWidth > 0)
                {
                    using (Pen pen = new Pen(BorderColor, BorderWidth))
                    {
                        e.Graphics.DrawPath(pen, path);
                    }
                }
            }
        }
    }

    public class NeonButton : Control
    {
        public int CornerRadius { get; set; }
        public Color FillColor { get; set; }
        public Color HoverColor { get; set; }
        public Color BorderColor { get; set; }
        public Color TextColor { get; set; }
        public bool IsOutlined { get; set; }

        private bool _hovered;
        private bool _pressed;

        public NeonButton()
        {
            CornerRadius = 8;
            FillColor = Theme.AccentRed;
            HoverColor = Color.FromArgb(255, 72, 98);
            BorderColor = Theme.AccentRed;
            TextColor = Theme.TextPrimary;
            IsOutlined = false;
            Font = new Font("Segoe UI", 9.5f, FontStyle.Bold);
            Cursor = Cursors.Hand;
            Size = new Size(140, 36);
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Color.Transparent;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            _hovered = true;
            Invalidate();
            base.OnMouseEnter(e);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            _hovered = false;
            _pressed = false;
            Invalidate();
            base.OnMouseLeave(e);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && Enabled)
            {
                _pressed = true;
                Invalidate();
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            _pressed = false;
            Invalidate();
            base.OnMouseUp(e);
        }

        protected override void OnEnabledChanged(EventArgs e)
        {
            Cursor = Enabled ? Cursors.Hand : Cursors.Default;
            Invalidate();
            base.OnEnabledChanged(e);
        }

        protected override void OnTextChanged(EventArgs e)
        {
            Invalidate();
            base.OnTextChanged(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle rect = new Rectangle(1, 1, Width - 3, Height - 3);
            if (_pressed && Enabled) rect.Offset(0, 1);

            Color fill;
            Color border;
            Color txt;

            if (!Enabled)
            {
                fill = Color.FromArgb(32, 37, 50);
                border = Theme.Border;
                txt = Theme.TextMuted;
            }
            else if (IsOutlined)
            {
                fill = _hovered ? Theme.BgCardHover : FillColor;
                border = _hovered ? BorderColor : Theme.BorderBright;
                txt = TextColor;
            }
            else
            {
                fill = _hovered ? HoverColor : FillColor;
                border = _hovered ? HoverColor : BorderColor;
                txt = TextColor;
            }

            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            using (SolidBrush br = new SolidBrush(fill))
            using (Pen pen = new Pen(border, 1.2f))
            {
                e.Graphics.FillPath(br, path);
                e.Graphics.DrawPath(pen, path);
            }

            TextFormatFlags flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
            TextRenderer.DrawText(e.Graphics, Text, Font, rect, txt, flags);
        }
    }

    public class MetricCard : RoundedPanel
    {
        private Label _lblTitle;
        private Label _lblValue;
        private Label _lblSub;

        public Color ValueColor
        {
            get { return _lblValue.ForeColor; }
            set { _lblValue.ForeColor = value; }
        }

        public string TitleText
        {
            get { return _lblTitle.Text; }
            set { _lblTitle.Text = value; }
        }

        public string ValueText
        {
            get { return _lblValue.Text; }
            set { _lblValue.Text = value; }
        }

        public string SubText
        {
            get { return _lblSub.Text; }
            set { _lblSub.Text = value; }
        }

        public MetricCard()
        {
            FillColor = Theme.BgCard;
            BorderColor = Theme.Border;
            CornerRadius = 10;
            Padding = new Padding(12, 10, 12, 8);

            _lblTitle = new Label();
            _lblTitle.Text = "METRICA";
            _lblTitle.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            _lblTitle.ForeColor = Theme.TextMuted;
            _lblTitle.BackColor = Color.Transparent;
            _lblTitle.AutoSize = false;
            _lblTitle.Dock = DockStyle.Top;
            _lblTitle.Height = 16;

            _lblValue = new Label();
            _lblValue.Text = "--";
            _lblValue.Font = new Font("Segoe UI", 17f, FontStyle.Bold);
            _lblValue.ForeColor = Theme.TextPrimary;
            _lblValue.BackColor = Color.Transparent;
            _lblValue.AutoSize = false;
            _lblValue.Dock = DockStyle.Fill;
            _lblValue.TextAlign = ContentAlignment.MiddleLeft;

            _lblSub = new Label();
            _lblSub.Text = "";
            _lblSub.Font = new Font("Segoe UI", 8f, FontStyle.Regular);
            _lblSub.ForeColor = Theme.TextSecondary;
            _lblSub.BackColor = Color.Transparent;
            _lblSub.AutoSize = false;
            _lblSub.Dock = DockStyle.Bottom;
            _lblSub.Height = 17;

            Controls.Add(_lblValue);
            Controls.Add(_lblSub);
            Controls.Add(_lblTitle);
        }
    }

    public class LivePingChart : Control
    {
        private readonly Queue<PingSample> _samples = new Queue<PingSample>();
        private const int MaxSamples = 60;
        public bool IsTunnelActive { get; set; }
        public double BaselineOffMs { get; set; }
        public string HeaderLabel { get; set; }

        public LivePingChart()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.BgCard;
            HeaderLabel = "LATÊNCIA EM TEMPO REAL (60s)";
            BaselineOffMs = -1;
            IsTunnelActive = false;
        }

        public void AddSample(PingSample sample)
        {
            _samples.Enqueue(sample);
            while (_samples.Count > MaxSamples) _samples.Dequeue();
            Invalidate();
        }

        public void ClearSamples()
        {
            _samples.Clear();
            Invalidate();
        }

        public PingSample[] GetSamplesArray()
        {
            return _samples.ToArray();
        }

        public void ComputeStats(out double last, out double avg, out double min, out double max, out double jitter, out double lossPct)
        {
            last = -1; avg = -1; min = -1; max = -1; jitter = 0; lossPct = 0;
            PingSample[] arr = _samples.ToArray();
            if (arr.Length == 0) return;

            int okCount = 0;
            double sum = 0;
            double prevOk = -1;
            double jSum = 0;
            int jCount = 0;

            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i].Success && arr[i].Ms >= 0)
                {
                    double v = arr[i].Ms;
                    okCount++;
                    sum += v;
                    last = v;
                    if (min < 0 || v < min) min = v;
                    if (max < 0 || v > max) max = v;
                    if (prevOk >= 0)
                    {
                        jSum += Math.Abs(v - prevOk);
                        jCount++;
                    }
                    prevOk = v;
                }
                else
                {
                    last = -1;
                }
            }

            if (okCount > 0)
            {
                avg = Math.Round(sum / okCount, 1);
                jitter = jCount > 0 ? Math.Round(jSum / jCount, 1) : 0;
            }
            lossPct = Math.Round(((arr.Length - okCount) * 100.0) / arr.Length, 1);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Rectangle outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath bgPath = Theme.CreateRoundedRect(outer, 10))
            using (SolidBrush bgBrush = new SolidBrush(Theme.BgCard))
            using (Pen borderPen = new Pen(Theme.Border, 1))
            {
                g.FillPath(bgBrush, bgPath);
                g.DrawPath(borderPen, bgPath);
            }

            using (Font fTitle = new Font("Segoe UI", 8f, FontStyle.Bold))
            using (SolidBrush bTitle = new SolidBrush(Theme.TextMuted))
            {
                g.DrawString(HeaderLabel, fTitle, bTitle, 14, 10);
            }

            Rectangle plot = new Rectangle(46, 32, Width - 62, Height - 48);
            if (plot.Width < 40 || plot.Height < 30) return;

            PingSample[] arr = _samples.ToArray();
            double maxVal = 40.0;
            double minVal = 0.0;
            double avgVal = -1;
            double okSum = 0;
            int okCnt = 0;

            for (int i = 0; i < arr.Length; i++)
            {
                if (arr[i].Success && arr[i].Ms >= 0)
                {
                    if (arr[i].Ms > maxVal) maxVal = arr[i].Ms;
                    okSum += arr[i].Ms;
                    okCnt++;
                }
            }
            if (BaselineOffMs > maxVal) maxVal = BaselineOffMs;
            if (okCnt > 0) avgVal = okSum / okCnt;

            maxVal = Math.Ceiling(maxVal * 1.18 / 10.0) * 10.0;
            if (maxVal < 30) maxVal = 30;

            // Grid horizontal
            using (Pen gridPen = new Pen(Color.FromArgb(42, 48, 66), 1))
            using (Font fAxis = new Font("Segoe UI", 7.5f, FontStyle.Regular))
            using (SolidBrush bAxis = new SolidBrush(Theme.TextMuted))
            {
                int steps = 4;
                for (int i = 0; i <= steps; i++)
                {
                    float frac = (float)i / steps;
                    float y = plot.Bottom - frac * plot.Height;
                    g.DrawLine(gridPen, plot.Left, y, plot.Right, y);
                    int valLabel = (int)Math.Round(minVal + frac * (maxVal - minVal));
                    string txt = valLabel + "ms";
                    SizeF sz = g.MeasureString(txt, fAxis);
                    g.DrawString(txt, fAxis, bAxis, plot.Left - sz.Width - 6, y - sz.Height / 2f);
                }
            }

            // Linha de baseline OFF (quando benchmark executado)
            if (BaselineOffMs > 0)
            {
                float by = plot.Bottom - (float)((BaselineOffMs - minVal) / (maxVal - minVal)) * plot.Height;
                using (Pen basePen = new Pen(Color.FromArgb(190, 255, 176, 32), 1.3f))
                using (Font fLbl = new Font("Segoe UI", 7.2f, FontStyle.Bold))
                using (SolidBrush bLbl = new SolidBrush(Theme.AccentAmber))
                {
                    basePen.DashStyle = DashStyle.Dash;
                    g.DrawLine(basePen, plot.Left, by, plot.Right, by);
                    string tag = string.Format("Sem LAGFREE: {0:0.0} ms", BaselineOffMs);
                    SizeF tsz = g.MeasureString(tag, fLbl);
                    g.DrawString(tag, fLbl, bLbl, plot.Right - tsz.Width - 2, Math.Max(plot.Top, by - tsz.Height - 1));
                }
            }

            // Linha media atual
            if (avgVal > 0)
            {
                float ay = plot.Bottom - (float)((avgVal - minVal) / (maxVal - minVal)) * plot.Height;
                using (Pen avgPen = new Pen(Color.FromArgb(100, 139, 149, 176), 1f))
                {
                    avgPen.DashStyle = DashStyle.Dot;
                    g.DrawLine(avgPen, plot.Left, ay, plot.Right, ay);
                }
            }

            if (arr.Length < 2)
            {
                using (Font fWait = new Font("Segoe UI", 9f, FontStyle.Regular))
                using (SolidBrush bWait = new SolidBrush(Theme.TextMuted))
                {
                    string msg = "Coletando amostras em tempo real...";
                    SizeF msz = g.MeasureString(msg, fWait);
                    g.DrawString(msg, fWait, bWait, plot.Left + (plot.Width - msz.Width) / 2f, plot.Top + (plot.Height - msz.Height) / 2f);
                }
                return;
            }

            Color lineColor = IsTunnelActive ? Theme.AccentGreen : Theme.AccentRed;
            List<PointF> linePts = new List<PointF>();
            List<PointF> lossPts = new List<PointF>();

            float xStep = (float)plot.Width / (MaxSamples - 1);
            int startIdx = MaxSamples - arr.Length;

            for (int i = 0; i < arr.Length; i++)
            {
                float x = plot.Left + (startIdx + i) * xStep;
                if (arr[i].Success && arr[i].Ms >= 0)
                {
                    double clamped = Math.Max(minVal, Math.Min(maxVal, arr[i].Ms));
                    float y = plot.Bottom - (float)((clamped - minVal) / (maxVal - minVal)) * plot.Height;
                    linePts.Add(new PointF(x, y));
                }
                else
                {
                    lossPts.Add(new PointF(x, plot.Bottom - 4));
                }
            }

            if (linePts.Count >= 2)
            {
                using (GraphicsPath areaPath = new GraphicsPath())
                {
                    areaPath.AddLine(linePts[0].X, plot.Bottom, linePts[0].X, linePts[0].Y);
                    areaPath.AddLines(linePts.ToArray());
                    areaPath.AddLine(linePts[linePts.Count - 1].X, linePts[linePts.Count - 1].Y, linePts[linePts.Count - 1].X, plot.Bottom);
                    areaPath.CloseFigure();

                    using (LinearGradientBrush areaBrush = new LinearGradientBrush(
                        new RectangleF(plot.Left, plot.Top, plot.Width, plot.Height),
                        Color.FromArgb(85, lineColor.R, lineColor.G, lineColor.B),
                        Color.FromArgb(4, lineColor.R, lineColor.G, lineColor.B),
                        90f))
                    {
                        g.FillPath(areaBrush, areaPath);
                    }
                }

                using (Pen linePen = new Pen(lineColor, 2.2f))
                {
                    linePen.LineJoin = LineJoin.Round;
                    linePen.StartCap = LineCap.Round;
                    linePen.EndCap = LineCap.Round;
                    g.DrawLines(linePen, linePts.ToArray());
                }

                // Ponto atual com brilho
                PointF lastPt = linePts[linePts.Count - 1];
                using (SolidBrush halo = new SolidBrush(Color.FromArgb(70, lineColor.R, lineColor.G, lineColor.B)))
                using (SolidBrush dot = new SolidBrush(lineColor))
                {
                    g.FillEllipse(halo, lastPt.X - 7, lastPt.Y - 7, 14, 14);
                    g.FillEllipse(dot, lastPt.X - 3.5f, lastPt.Y - 3.5f, 7, 7);
                }
            }

            if (lossPts.Count > 0)
            {
                using (SolidBrush errBrush = new SolidBrush(Theme.AccentRed))
                {
                    for (int i = 0; i < lossPts.Count; i++)
                    {
                        g.FillEllipse(errBrush, lossPts[i].X - 3, lossPts[i].Y - 3, 6, 6);
                    }
                }
            }
        }
    }
}
