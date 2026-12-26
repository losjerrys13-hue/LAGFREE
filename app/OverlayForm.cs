using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LagFree
{
    public class OverlayForm : Form
    {
        private const int GWL_EXSTYLE = -20;
        private const int WS_EX_LAYERED = 0x80000;
        private const int WS_EX_TRANSPARENT = 0x20;

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        private static extern int SendMessage(IntPtr hWnd, int msg, int wParam, int lParam);

        private const int WM_NCLBUTTONDOWN = 0xA1;
        private const int HTCAPTION = 0x2;

        private string _gameName = "ARC Raiders";
        private string _regionName = "NA-VA";
        private string _matchInfo = "";
        private bool _tunnelOn = false;
        private bool _gameRunning = false;
        private double _pingMs = -1;
        private double _jitterMs = 0;
        private double _lossPct = 0;
        private bool _clickThrough = false;
        private readonly Queue<double> _spark = new Queue<double>();
        private const int MaxSpark = 30;
        private Rectangle _closeRect = new Rectangle(246, 6, 22, 22);

        public event EventHandler OverlayClosedByUser;
        public event EventHandler PositionChanged;

        public OverlayForm()
        {
            FormBorderStyle = FormBorderStyle.None;
            TopMost = true;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            Size = new Size(276, 122);
            BackColor = Theme.BgMain;
            Opacity = 0.91;
            DoubleBuffered = true;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        public void SetClickThrough(bool enabled)
        {
            _clickThrough = enabled;
            if (!IsHandleCreated) return;
            int ex = GetWindowLong(Handle, GWL_EXSTYLE);
            if (enabled)
                SetWindowLong(Handle, GWL_EXSTYLE, ex | WS_EX_LAYERED | WS_EX_TRANSPARENT);
            else
                SetWindowLong(Handle, GWL_EXSTYLE, (ex | WS_EX_LAYERED) & ~WS_EX_TRANSPARENT);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            using (GraphicsPath rgnPath = Theme.CreateRoundedRect(new Rectangle(0, 0, Width, Height), 12))
            {
                Region old = Region;
                Region = new Region(rgnPath);
                if (old != null) old.Dispose();
            }
            if (_clickThrough) SetClickThrough(true);
        }

        public void UpdateTelemetry(string gameName, string regionShort, bool tunnelOn, bool gameRunning, double pingMs, double jitterMs, double lossPct)
        {
            UpdateTelemetry(gameName, regionShort, tunnelOn, gameRunning, pingMs, jitterMs, lossPct, null);
        }

        public void UpdateTelemetry(string gameName, string regionShort, bool tunnelOn, bool gameRunning, double pingMs, double jitterMs, double lossPct, string matchInfo)
        {
            _gameName = gameName ?? "-";
            _regionName = regionShort ?? "-";
            _matchInfo = matchInfo ?? "";
            _tunnelOn = tunnelOn;
            _gameRunning = gameRunning;
            _pingMs = pingMs;
            _jitterMs = jitterMs;
            _lossPct = lossPct;

            _spark.Enqueue(pingMs);
            while (_spark.Count > MaxSpark) _spark.Dequeue();

            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && !_clickThrough)
            {
                if (_closeRect.Contains(e.Location))
                {
                    if (OverlayClosedByUser != null) OverlayClosedByUser(this, EventArgs.Empty);
                    Hide();
                    return;
                }
                ReleaseCapture();
                SendMessage(Handle, WM_NCLBUTTONDOWN, HTCAPTION, 0);
                if (PositionChanged != null) PositionChanged(this, EventArgs.Empty);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;

            Color accent = _tunnelOn ? Theme.AccentGreen : Theme.AccentRed;
            Rectangle outer = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Theme.CreateRoundedRect(outer, 12))
            using (SolidBrush bg = new SolidBrush(Theme.BgMain))
            using (Pen border = new Pen(accent, 1.5f))
            {
                g.FillPath(bg, path);
                g.DrawPath(border, path);
            }

            // Header: dot + LAGFREE + badge
            using (SolidBrush dotBrush = new SolidBrush(accent))
            {
                g.FillEllipse(dotBrush, 12, 13, 8, 8);
            }
            using (Font fBrand = new Font("Segoe UI", 8.5f, FontStyle.Bold))
            using (SolidBrush bText = new SolidBrush(Theme.TextPrimary))
            {
                g.DrawString("LAGFREE", fBrand, bText, 24, 9);
            }

            string badgeTxt = _tunnelOn ? "WARP ON" : "WARP OFF";
            using (Font fBadge = new Font("Segoe UI", 7f, FontStyle.Bold))
            using (SolidBrush bBadgeBg = new SolidBrush(Color.FromArgb(45, accent.R, accent.G, accent.B)))
            using (SolidBrush bBadgeTxt = new SolidBrush(accent))
            {
                Rectangle badgeRect = new Rectangle(92, 9, 64, 17);
                using (GraphicsPath bp = Theme.CreateRoundedRect(badgeRect, 5))
                {
                    g.FillPath(bBadgeBg, bp);
                }
                TextRenderer.DrawText(g, badgeTxt, fBadge, badgeRect, accent, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            if (_gameRunning)
            {
                using (Font fRun = new Font("Segoe UI", 6.8f, FontStyle.Bold))
                using (SolidBrush bRunBg = new SolidBrush(Color.FromArgb(45, 56, 189, 248)))
                {
                    Rectangle rRect = new Rectangle(162, 9, 76, 17);
                    using (GraphicsPath rp = Theme.CreateRoundedRect(rRect, 5))
                    {
                        g.FillPath(bRunBg, rp);
                    }
                    TextRenderer.DrawText(g, "JOGO ATIVO", fRun, rRect, Theme.AccentCyan, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }

            if (!_clickThrough)
            {
                using (Font fX = new Font("Segoe UI", 9f, FontStyle.Bold))
                {
                    TextRenderer.DrawText(g, "×", fX, _closeRect, Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
                }
            }

            // Linha do jogo e regiao
            string gameLine = string.IsNullOrEmpty(_matchInfo)
                ? string.Format("{0}  •  {1}", _gameName, _regionName)
                : string.Format("{0}  •  {1}  •  {2}", _gameName, _regionName, _matchInfo);
            using (Font fGame = new Font("Segoe UI", 8f, FontStyle.Regular))
            using (SolidBrush bSec = new SolidBrush(Theme.TextSecondary))
            {
                Rectangle gRect = new Rectangle(12, 30, Width - 24, 16);
                TextRenderer.DrawText(g, gameLine, fGame, gRect, Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            // Ping grande + metricas
            string pingStr = _pingMs >= 0 ? string.Format("{0:0} ms", _pingMs) : "ERR";
            Color pingColor = _pingMs < 0 ? Theme.AccentRed : (_tunnelOn ? Theme.AccentGreen : Theme.TextPrimary);
            using (Font fPing = new Font("Segoe UI", 22f, FontStyle.Bold))
            using (SolidBrush bPing = new SolidBrush(pingColor))
            {
                g.DrawString(pingStr, fPing, bPing, 10, 44);
            }

            using (Font fStat = new Font("Segoe UI", 7.8f, FontStyle.Bold))
            using (SolidBrush bStat = new SolidBrush(Theme.TextSecondary))
            {
                string s1 = string.Format("JIT  {0:0.0} ms", _jitterMs);
                string s2 = string.Format("LOSS {0:0.0}%", _lossPct);
                g.DrawString(s1, fStat, bStat, 152, 50);
                using (SolidBrush bLoss = new SolidBrush(_lossPct > 0 ? Theme.AccentRed : Theme.TextSecondary))
                {
                    g.DrawString(s2, fStat, bLoss, 152, 66);
                }
            }

            // Mini sparkline
            double[] arr = _spark.ToArray();
            Rectangle spRect = new Rectangle(12, 88, Width - 24, 24);
            using (Pen baseLine = new Pen(Color.FromArgb(40, 255, 255, 255), 1))
            {
                g.DrawLine(baseLine, spRect.Left, spRect.Bottom, spRect.Right, spRect.Bottom);
            }

            if (arr.Length >= 2)
            {
                double maxV = 30;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] > maxV) maxV = arr[i];
                }
                maxV *= 1.15;
                List<PointF> pts = new List<PointF>();
                float step = (float)spRect.Width / (MaxSpark - 1);
                int offset = MaxSpark - arr.Length;
                for (int i = 0; i < arr.Length; i++)
                {
                    if (arr[i] < 0) continue;
                    float x = spRect.Left + (offset + i) * step;
                    float y = spRect.Bottom - (float)(arr[i] / maxV) * spRect.Height;
                    pts.Add(new PointF(x, y));
                }
                if (pts.Count >= 2)
                {
                    using (Pen spPen = new Pen(accent, 1.8f))
                    {
                        spPen.LineJoin = LineJoin.Round;
                        g.DrawLines(spPen, pts.ToArray());
                    }
                }
            }
        }
    }
}
