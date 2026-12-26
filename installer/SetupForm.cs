using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace LagFreeSetup
{
    public class SetupForm : Form
    {
        private static readonly Color BgMain = Color.FromArgb(13, 15, 20);
        private static readonly Color BgCard = Color.FromArgb(23, 27, 38);
        private static readonly Color BgInput = Color.FromArgb(16, 19, 28);
        private static readonly Color Border = Color.FromArgb(37, 43, 61);
        private static readonly Color AccentRed = Color.FromArgb(255, 46, 76);
        private static readonly Color AccentGreen = Color.FromArgb(0, 229, 160);
        private static readonly Color AccentGreenDark = Color.FromArgb(0, 168, 118);
        private static readonly Color AccentCyan = Color.FromArgb(56, 189, 248);
        private static readonly Color TextPrimary = Color.FromArgb(243, 245, 249);
        private static readonly Color TextSecondary = Color.FromArgb(139, 149, 176);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        private TextBox _txtDir;
        private Button _btnBrowse;
        private CheckBox _chkDesktop;
        private CheckBox _chkStartMenu;
        private CheckBox _chkWarp;
        private CheckBox _chkWireGuard;
        private CheckBox _chkLaunch;
        private ProgressBar _progress;
        private Label _lblStatus;
        private TextBox _txtLog;
        private Button _btnCancel;
        private Button _btnInstall;

        private bool _installing = false;
        private bool _completed = false;
        private string _installedExePath = "";

        public SetupForm()
        {
            Text = "LAGFREE — Instalador Oficial v" + InstallerEngine.AppVersion;
            Size = new Size(600, 520);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = BgMain;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5f);

            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            BuildUI();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try
            {
                int dark = 1;
                if (DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int)) != 0)
                    DwmSetWindowAttribute(Handle, 19, ref dark, sizeof(int));
            }
            catch { }
        }

        private void BuildUI()
        {
            // Header
            Panel header = new Panel();
            header.Dock = DockStyle.Top;
            header.Height = 76;
            header.BackColor = BgCard;
            Controls.Add(header);

            Panel accentLine = new Panel();
            accentLine.Dock = DockStyle.Bottom;
            accentLine.Height = 2;
            accentLine.BackColor = AccentRed;
            header.Controls.Add(accentLine);

            Label lblBrand = new Label();
            lblBrand.Text = "LAGFREE";
            lblBrand.Font = new Font("Segoe UI", 20f, FontStyle.Bold);
            lblBrand.ForeColor = AccentRed;
            lblBrand.Location = new Point(22, 12);
            lblBrand.Size = new Size(180, 34);
            header.Controls.Add(lblBrand);

            Label lblTag = new Label();
            lblTag.Text = "Instalador Oficial  •  Gaming Route Optimizer  •  Windows 10/11 (x64)";
            lblTag.Font = new Font("Segoe UI", 8.6f, FontStyle.Bold);
            lblTag.ForeColor = TextSecondary;
            lblTag.Location = new Point(24, 46);
            lblTag.Size = new Size(540, 20);
            header.Controls.Add(lblTag);

            // Diretorio
            int y = 94;
            Label lblDir = new Label();
            lblDir.Text = "PASTA DE INSTALAÇÃO";
            lblDir.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            lblDir.ForeColor = TextSecondary;
            lblDir.Location = new Point(24, y);
            lblDir.Size = new Size(400, 16);
            Controls.Add(lblDir);

            _txtDir = new TextBox();
            _txtDir.Text = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "LAGFREE");
            _txtDir.Location = new Point(24, y + 20);
            _txtDir.Size = new Size(430, 27);
            _txtDir.BackColor = BgInput;
            _txtDir.ForeColor = TextPrimary;
            _txtDir.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(_txtDir);

            _btnBrowse = new Button();
            _btnBrowse.Text = "Alterar...";
            _btnBrowse.Location = new Point(464, y + 18);
            _btnBrowse.Size = new Size(96, 29);
            _btnBrowse.FlatStyle = FlatStyle.Flat;
            _btnBrowse.FlatAppearance.BorderColor = AccentCyan;
            _btnBrowse.BackColor = BgCard;
            _btnBrowse.ForeColor = TextPrimary;
            _btnBrowse.Cursor = Cursors.Hand;
            _btnBrowse.Click += BtnBrowse_Click;
            Controls.Add(_btnBrowse);

            // Opcoes
            y += 62;
            Panel optCard = new Panel();
            optCard.Location = new Point(24, y);
            optCard.Size = new Size(536, 152);
            optCard.BackColor = BgCard;
            optCard.Paint += delegate(object s, PaintEventArgs pe)
            {
                using (Pen p = new Pen(Border, 1))
                    pe.Graphics.DrawRectangle(p, 0, 0, optCard.Width - 1, optCard.Height - 1);
            };
            Controls.Add(optCard);

            _chkDesktop = MakeCheck("Criar atalho na Área de Trabalho", true, 16, 12, TextPrimary);
            _chkStartMenu = MakeCheck("Criar atalho no Menu Iniciar", true, 16, 38, TextPrimary);
            _chkWarp = MakeCheck("Gerar conta Cloudflare WARP gratuita e exclusiva para este PC", true, 16, 64, AccentGreen);
            _chkWireGuard = MakeCheck("Instalar WireGuard oficial (opcional — modo isolado já funciona)", false, 16, 90, TextSecondary);
            _chkLaunch = MakeCheck("Abrir LAGFREE ao concluir a instalação", true, 16, 116, AccentCyan);

            optCard.Controls.Add(_chkDesktop);
            optCard.Controls.Add(_chkStartMenu);
            optCard.Controls.Add(_chkWarp);
            optCard.Controls.Add(_chkWireGuard);
            optCard.Controls.Add(_chkLaunch);

            // Progresso & log
            y += 166;
            _lblStatus = new Label();
            _lblStatus.Text = "Pronto para instalar. Cada PC gera suas próprias chaves gratuitas (zero dados pessoais).";
            _lblStatus.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _lblStatus.ForeColor = TextSecondary;
            _lblStatus.Location = new Point(24, y);
            _lblStatus.Size = new Size(536, 18);
            Controls.Add(_lblStatus);

            _progress = new ProgressBar();
            _progress.Location = new Point(24, y + 22);
            _progress.Size = new Size(536, 16);
            _progress.Minimum = 0;
            _progress.Maximum = 100;
            _progress.Value = 0;
            Controls.Add(_progress);

            _txtLog = new TextBox();
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.Location = new Point(24, y + 46);
            _txtLog.Size = new Size(536, 66);
            _txtLog.BackColor = BgInput;
            _txtLog.ForeColor = TextSecondary;
            _txtLog.BorderStyle = BorderStyle.FixedSingle;
            _txtLog.Font = new Font("Consolas", 8.0f);
            Controls.Add(_txtLog);

            // Botoes inferiores
            int by = 436;
            _btnCancel = new Button();
            _btnCancel.Text = "Cancelar";
            _btnCancel.Location = new Point(288, by);
            _btnCancel.Size = new Size(106, 36);
            _btnCancel.FlatStyle = FlatStyle.Flat;
            _btnCancel.FlatAppearance.BorderColor = Border;
            _btnCancel.BackColor = BgCard;
            _btnCancel.ForeColor = TextSecondary;
            _btnCancel.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            _btnCancel.Cursor = Cursors.Hand;
            _btnCancel.Click += delegate { if (!_installing) Close(); };
            Controls.Add(_btnCancel);

            _btnInstall = new Button();
            _btnInstall.Text = "Instalar Agora";
            _btnInstall.Location = new Point(404, by);
            _btnInstall.Size = new Size(156, 36);
            _btnInstall.FlatStyle = FlatStyle.Flat;
            _btnInstall.FlatAppearance.BorderColor = AccentGreen;
            _btnInstall.BackColor = AccentGreenDark;
            _btnInstall.ForeColor = Color.FromArgb(10, 14, 18);
            _btnInstall.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            _btnInstall.Cursor = Cursors.Hand;
            _btnInstall.Click += BtnInstall_Click;
            Controls.Add(_btnInstall);
        }

        private static CheckBox MakeCheck(string text, bool isChecked, int x, int y, Color color)
        {
            CheckBox cb = new CheckBox();
            cb.Text = text;
            cb.Checked = isChecked;
            cb.Location = new Point(x, y);
            cb.Size = new Size(504, 22);
            cb.ForeColor = color;
            cb.BackColor = Color.Transparent;
            cb.Font = new Font("Segoe UI", 8.4f, FontStyle.Bold);
            return cb;
        }

        private void BtnBrowse_Click(object sender, EventArgs e)
        {
            using (FolderBrowserDialog fbd = new FolderBrowserDialog())
            {
                fbd.Description = "Escolha onde instalar o LAGFREE:";
                fbd.SelectedPath = _txtDir.Text;
                if (fbd.ShowDialog(this) == DialogResult.OK)
                {
                    _txtDir.Text = fbd.SelectedPath;
                }
            }
        }

        private async void BtnInstall_Click(object sender, EventArgs e)
        {
            if (_completed)
            {
                if (_chkLaunch.Checked && File.Exists(_installedExePath))
                {
                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo();
                        psi.FileName = _installedExePath;
                        psi.WorkingDirectory = Path.GetDirectoryName(_installedExePath);
                        psi.UseShellExecute = true;
                        Process.Start(psi);
                    }
                    catch { }
                }
                Close();
                return;
            }

            if (_installing) return;
            _installing = true;
            SetInputsEnabled(false);
            _btnInstall.Text = "Instalando...";

            InstallOptions opts = new InstallOptions();
            opts.InstallDir = _txtDir.Text.Trim();
            opts.CreateDesktopShortcut = _chkDesktop.Checked;
            opts.CreateStartMenuShortcut = _chkStartMenu.Checked;
            opts.ProvisionWarpKeys = _chkWarp.Checked;
            opts.InstallWireGuard = _chkWireGuard.Checked;
            opts.LaunchAfterInstall = _chkLaunch.Checked;

            try
            {
                await InstallerEngine.RunInstallAsync(opts, delegate(int pct, string msg)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try
                        {
                            BeginInvoke(new Action(delegate
                            {
                                _progress.Value = Math.Max(0, Math.Min(100, pct));
                                _lblStatus.Text = msg;
                                _txtLog.AppendText(string.Format("[{0}] {1}{2}", DateTime.Now.ToString("HH:mm:ss"), msg, Environment.NewLine));
                            }));
                        }
                        catch { }
                    }
                });

                if (IsDisposed) return;
                _completed = true;
                _installedExePath = Path.Combine(opts.InstallDir, "LAGFREE.exe");
                _lblStatus.ForeColor = AccentGreen;
                _lblStatus.Text = "Instalação concluída! Clique em Concluir para iniciar.";
                _btnInstall.Text = "Concluir";
                _btnInstall.Enabled = true;
                _btnCancel.Enabled = false;
                _chkLaunch.Enabled = true;
            }
            catch (Exception ex)
            {
                if (IsDisposed) return;
                _lblStatus.ForeColor = AccentRed;
                _lblStatus.Text = "Falha na instalação.";
                _txtLog.AppendText("ERRO: " + ex.Message + Environment.NewLine);
                MessageBox.Show(this, "Erro durante a instalação:\n\n" + ex.Message, "LAGFREE Setup", MessageBoxButtons.OK, MessageBoxIcon.Error);
                SetInputsEnabled(true);
                _btnInstall.Text = "Tentar Novamente";
            }
            finally
            {
                _installing = false;
            }
        }

        private void SetInputsEnabled(bool enabled)
        {
            _txtDir.Enabled = enabled;
            _btnBrowse.Enabled = enabled;
            _chkDesktop.Enabled = enabled;
            _chkStartMenu.Enabled = enabled;
            _chkWarp.Enabled = enabled;
            _chkWireGuard.Enabled = enabled;
            _chkLaunch.Enabled = enabled;
            _btnCancel.Enabled = enabled;
            _btnInstall.Enabled = enabled;
        }

        public void RenderPreview(string outPngPath)
        {
            string parent = Path.GetDirectoryName(outPngPath);
            if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
            _progress.Value = 72;
            _lblStatus.Text = "Gerando conta Cloudflare WARP gratuita e exclusiva para este PC...";
            _txtLog.AppendText("[21:15:00] Extraindo arquivos do LAGFREE..." + Environment.NewLine);
            _txtLog.AppendText("[21:15:02] Registrando dispositivo na Cloudflare WARP..." + Environment.NewLine);

            Opacity = 0.01;
            Show();
            PerformLayout();
            Refresh();
            Application.DoEvents();
            using (Bitmap bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(outPngPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            Hide();
        }
    }
}
