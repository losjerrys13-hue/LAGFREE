using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LagFree
{
    public class MainForm : Form
    {
        private readonly string _baseDir;
        private readonly string _configsDir;
        private AppConfig _config;
        private List<RouteProfile> _routes;
        private List<RegionTarget> _regions;
        private GameEntry _selectedGame;

        private bool _isBusy = false;
        private bool _tunnelOn = false;
        private bool _perAppOn = false;
        private string _activeTunnelName = "";
        private string _autoActivatedForGameId = "";
        private string _manualOffForGameId = "";
        private bool _isProbing = false;
        private bool _forceExit = false;
        private bool _suppressSelectionEvents = false;
        private bool _lastWgInstalled = false;
        private bool _timersStarted = false;
        private HashSet<string> _runningProcs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private DateTime _autoCooldownUntil = DateTime.MinValue;

        // Auto Match Server Detection & Smart Routing
        private MatchDetector _matchDetector;
        private DetectedMatchServer _lastDetectedServer;
        private string _pendingRegionId = "";
        private int _pendingRegionTicks = 0;
        private DateTime _lastAutoSwitchAt = DateTime.MinValue;
        private string _lastAutoDecisionSummary = "";
        private bool _isCalibrating = false;
        private bool _isResolvingGeo = false;

        // Timers
        private Timer _pingTimer;
        private Timer _monitorTimer;
        private Timer _traceTimer;

        // Overlay & Tray
        private OverlayForm _overlay;
        private NotifyIcon _trayIcon;

        // Banner
        private Panel _bannerPanel;
        private Label _lblBanner;
        private NeonButton _btnBannerAction;

        // Sidebar
        private ListBox _lstGames;
        private Label _lblStatusPill;
        private CheckBox _chkGlobalAuto;
        private CheckBox _chkPerAppOnly;

        // Main Header & Controls
        private Label _lblGameTitle;
        private Label _lblGameProcStatus;
        private ComboBox _cmbRoute;
        private ComboBox _cmbRegion;
        private CheckBox _chkGameAuto;
        private CheckBox _chkAutoMatch;
        private NeonButton _btnLaunchGame;
        private NeonButton _btnToggleOverlay;
        private CheckBox _chkClickThrough;

        // Action & Status
        private NeonButton _btnToggleTunnel;
        private Label _lblTunnelMeta;
        private Label _lblExitIp;
        private Label _lblEndpoint;

        // Metrics & Chart
        private MetricCard _cardPing;
        private MetricCard _cardJitter;
        private MetricCard _cardStats;
        private MetricCard _cardLoss;
        private LivePingChart _chart;

        // Diagnostics & Log
        private NeonButton _btnBench;
        private NeonButton _btnOptimize;
        private NeonButton _btnCalibrate;
        private NeonButton _btnServers;
        private Label _lblDiagResult;
        private TextBox _txtLog;

        // OTA Updater
        private NeonButton _btnUpdate;
        private UpdateCheckResult _latestUpdate;
        private bool _isCheckingUpdate = false;
        private readonly string _updatedFromVersion;

        public MainForm(string baseDir) : this(baseDir, "")
        {
        }

        public MainForm(string baseDir, string updatedFromVersion)
        {
            _baseDir = baseDir;
            _updatedFromVersion = updatedFromVersion ?? "";
            _configsDir = Path.Combine(baseDir, "configs");
            _routes = Catalog.LoadRoutes(_configsDir);
            _regions = Catalog.GetRegions();
            _config = ConfigStore.Load(_baseDir);
            _matchDetector = new MatchDetector(_configsDir);

            Text = "LAGFREE — Gaming Route Optimizer v" + AppMeta.Version;
            Size = new Size(1120, 720);
            MinimumSize = new Size(980, 650);
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgMain;
            ForeColor = Theme.TextPrimary;
            Font = new Font("Segoe UI", 9.5f);

            string icoPath = Path.Combine(_baseDir, @"app\lagfree.ico");
            if (File.Exists(icoPath))
            {
                try { Icon = new Icon(icoPath); } catch { }
            }
            if (Icon == null)
            {
                try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            }

            BuildUI();
            InitOverlay();
            InitTray();
            _runningProcs = NetworkEngine.GetRunningProcessNames();
            RefreshGameList();
            LoadSelectedGameIntoUI();
            RefreshBanner();

            Log("LAGFREE v" + AppMeta.Version + " iniciado. " + _config.Games.Count + " jogo(s) configurado(s) e " + _routes.Count + " perfil(is) de rota.");
            if (!NetworkEngine.IsWireGuardInstalled())
                Log("AVISO: WireGuard oficial ainda não instalado. Clique no botão laranja no topo para instalar em 1 clique.");
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (!_timersStarted)
            {
                _timersStarted = true;
                if (!_forceExit) PerAppTunnel.CleanupOrphaned(_baseDir);
                InitTimers();

                if (!string.IsNullOrEmpty(_updatedFromVersion))
                {
                    Log(string.Format("Atualização OTA concluída com sucesso: v{0} → v{1}!", _updatedFromVersion, AppMeta.Version));
                }

                if (!_forceExit && _config.AutoMatchRouting && !_tunnelOn && !SmartRouter.IsCacheCompleteAndFresh(_baseDir))
                {
                    RunBackgroundCalibrationAsync(false);
                }

                if (!_forceExit)
                {
                    System.Threading.Tasks.Task.Run(delegate
                    {
                        System.Threading.Thread.Sleep(3000);
                        if (!IsDisposed && IsHandleCreated)
                        {
                            try { BeginInvoke(new Action(delegate { CheckForUpdatesAsync(false); })); } catch { }
                        }
                    });
                }
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ApplyDarkTitleBar(Handle);
        }

        private void BuildUI()
        {
            // Banner condicional no topo
            _bannerPanel = new Panel();
            _bannerPanel.Dock = DockStyle.Top;
            _bannerPanel.Size = new Size(1104, 44);
            _bannerPanel.BackColor = Color.FromArgb(52, 34, 16);
            _bannerPanel.Visible = false;

            _lblBanner = new Label();
            _lblBanner.ForeColor = Theme.AccentAmber;
            _lblBanner.Font = new Font("Segoe UI", 8.6f, FontStyle.Bold);
            _lblBanner.Location = new Point(16, 0);
            _lblBanner.Size = new Size(800, 44);
            _lblBanner.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            _lblBanner.TextAlign = ContentAlignment.MiddleLeft;
            _bannerPanel.Controls.Add(_lblBanner);

            _btnBannerAction = new NeonButton();
            _btnBannerAction.Text = "Instalar WireGuard (1 clique)";
            _btnBannerAction.FillColor = Theme.AccentAmber;
            _btnBannerAction.HoverColor = Color.FromArgb(255, 200, 80);
            _btnBannerAction.BorderColor = Theme.AccentAmber;
            _btnBannerAction.TextColor = Color.FromArgb(16, 16, 16);
            _btnBannerAction.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            _btnBannerAction.Size = new Size(248, 30);
            _btnBannerAction.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnBannerAction.Location = new Point(_bannerPanel.Width - 264, 7);
            _btnBannerAction.Click += BtnBannerAction_Click;
            _bannerPanel.Controls.Add(_btnBannerAction);

            // Sidebar esquerda (280px)
            Panel sidebar = new Panel();
            sidebar.Dock = DockStyle.Left;
            sidebar.Size = new Size(280, 681);
            sidebar.BackColor = Theme.BgSidebar;
            sidebar.Padding = new Padding(14, 14, 14, 14);

            Panel sideBorder = new Panel();
            sideBorder.Dock = DockStyle.Right;
            sideBorder.Width = 1;
            sideBorder.BackColor = Theme.Border;
            sidebar.Controls.Add(sideBorder);

            Label lblBrand = new Label();
            lblBrand.Text = "LAGFREE";
            lblBrand.Font = new Font("Segoe UI", 18f, FontStyle.Bold);
            lblBrand.ForeColor = Theme.AccentRed;
            lblBrand.Location = new Point(16, 12);
            lblBrand.Size = new Size(150, 30);
            sidebar.Controls.Add(lblBrand);

            _lblStatusPill = new Label();
            _lblStatusPill.Text = "OFF";
            _lblStatusPill.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            _lblStatusPill.ForeColor = Theme.AccentRed;
            _lblStatusPill.BackColor = Color.FromArgb(40, 255, 46, 76);
            _lblStatusPill.TextAlign = ContentAlignment.MiddleCenter;
            _lblStatusPill.Location = new Point(188, 17);
            _lblStatusPill.Size = new Size(72, 22);
            sidebar.Controls.Add(_lblStatusPill);

            Label lblSubBrand = new Label();
            lblSubBrand.Text = "OPEN-SOURCE GAMING ROUTER";
            lblSubBrand.Font = new Font("Segoe UI", 7.3f, FontStyle.Bold);
            lblSubBrand.ForeColor = Theme.TextMuted;
            lblSubBrand.Location = new Point(18, 43);
            lblSubBrand.Size = new Size(240, 16);
            sidebar.Controls.Add(lblSubBrand);

            _btnUpdate = new NeonButton();
            _btnUpdate.Text = "v" + AppMeta.Version + "  •  Verificar Update (OTA)";
            _btnUpdate.IsOutlined = true;
            _btnUpdate.FillColor = Theme.BgCard;
            _btnUpdate.BorderColor = Theme.BorderBright;
            _btnUpdate.TextColor = Theme.TextSecondary;
            _btnUpdate.Font = new Font("Segoe UI", 7.6f, FontStyle.Bold);
            _btnUpdate.Location = new Point(16, 62);
            _btnUpdate.Size = new Size(248, 26);
            _btnUpdate.Click += BtnUpdate_Click;
            sidebar.Controls.Add(_btnUpdate);

            Label lblGamesHdr = new Label();
            lblGamesHdr.Text = "MEUS JOGOS";
            lblGamesHdr.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            lblGamesHdr.ForeColor = Theme.TextSecondary;
            lblGamesHdr.Location = new Point(16, 96);
            lblGamesHdr.Size = new Size(120, 18);
            sidebar.Controls.Add(lblGamesHdr);

            NeonButton btnAddGame = new NeonButton();
            btnAddGame.Text = "+ Adicionar Jogo";
            btnAddGame.FillColor = Theme.AccentRed;
            btnAddGame.HoverColor = Color.FromArgb(255, 78, 104);
            btnAddGame.Size = new Size(152, 32);
            btnAddGame.Location = new Point(16, 118);
            btnAddGame.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnAddGame.Click += BtnAddGame_Click;
            sidebar.Controls.Add(btnAddGame);

            NeonButton btnScan = new NeonButton();
            btnScan.Text = "Escanear";
            btnScan.IsOutlined = true;
            btnScan.FillColor = Theme.BgCard;
            btnScan.BorderColor = Theme.AccentCyan;
            btnScan.Size = new Size(90, 32);
            btnScan.Location = new Point(174, 118);
            btnScan.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnScan.Click += BtnScan_Click;
            sidebar.Controls.Add(btnScan);

            _lstGames = new ListBox();
            _lstGames.Location = new Point(16, 158);
            _lstGames.Size = new Size(248, 386);
            _lstGames.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left;
            _lstGames.BackColor = Theme.BgCard;
            _lstGames.ForeColor = Theme.TextPrimary;
            _lstGames.BorderStyle = BorderStyle.None;
            _lstGames.DrawMode = DrawMode.OwnerDrawFixed;
            _lstGames.ItemHeight = 56;
            _lstGames.DrawItem += LstGames_DrawItem;
            _lstGames.SelectedIndexChanged += LstGames_SelectedIndexChanged;
            sidebar.Controls.Add(_lstGames);

            NeonButton btnEdit = new NeonButton();
            btnEdit.Text = "Editar";
            btnEdit.IsOutlined = true;
            btnEdit.FillColor = Theme.BgCard;
            btnEdit.BorderColor = Theme.BorderBright;
            btnEdit.Size = new Size(120, 30);
            btnEdit.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnEdit.Location = new Point(16, sidebar.Height - 108);
            btnEdit.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnEdit.Click += BtnEditGame_Click;
            sidebar.Controls.Add(btnEdit);

            NeonButton btnRemove = new NeonButton();
            btnRemove.Text = "Remover";
            btnRemove.IsOutlined = true;
            btnRemove.FillColor = Theme.BgCard;
            btnRemove.BorderColor = Theme.AccentRedDark;
            btnRemove.TextColor = Color.FromArgb(255, 130, 146);
            btnRemove.Size = new Size(120, 30);
            btnRemove.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            btnRemove.Location = new Point(144, sidebar.Height - 108);
            btnRemove.Font = new Font("Segoe UI", 8.5f, FontStyle.Bold);
            btnRemove.Click += BtnRemoveGame_Click;
            sidebar.Controls.Add(btnRemove);

            _chkGlobalAuto = new CheckBox();
            _chkGlobalAuto.Text = "Monitor automático (auto ligar)";
            _chkGlobalAuto.Checked = _config.GlobalAutoMonitor;
            _chkGlobalAuto.ForeColor = Theme.TextSecondary;
            _chkGlobalAuto.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            _chkGlobalAuto.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            _chkGlobalAuto.Location = new Point(16, sidebar.Height - 68);
            _chkGlobalAuto.Size = new Size(252, 22);
            _chkGlobalAuto.CheckedChanged += delegate
            {
                _config.GlobalAutoMonitor = _chkGlobalAuto.Checked;
                ConfigStore.Save(_baseDir, _config);
                Log(_config.GlobalAutoMonitor ? "Auto-monitor ATIVADO." : "Auto-monitor pausado.");
            };
            sidebar.Controls.Add(_chkGlobalAuto);

            _chkPerAppOnly = new CheckBox();
            _chkPerAppOnly.Text = "Somente no Jogo (isolado)";
            _chkPerAppOnly.Checked = _config.PerAppRoutingOnly;
            _chkPerAppOnly.ForeColor = Theme.AccentCyan;
            _chkPerAppOnly.Font = new Font("Segoe UI", 8f, FontStyle.Bold);
            _chkPerAppOnly.Anchor = AnchorStyles.Bottom | AnchorStyles.Left;
            _chkPerAppOnly.Location = new Point(16, sidebar.Height - 42);
            _chkPerAppOnly.Size = new Size(252, 22);
            _chkPerAppOnly.CheckedChanged += delegate
            {
                _config.PerAppRoutingOnly = _chkPerAppOnly.Checked;
                ConfigStore.Save(_baseDir, _config);
                RefreshBanner();
                Log(_config.PerAppRoutingOnly
                    ? "Modo SOMENTE NO JOGO ativo: apenas o .exe do jogo passa pelo túnel; Windows, navegador e Discord ficam 100% diretos."
                    : "Modo WireGuard tradicional ativo (usa o arquivo .conf selecionado).");
            };
            sidebar.Controls.Add(_chkPerAppOnly);

            // Area principal direita usando TableLayoutPanel para zero sobreposicao em qualquer tamanho/DPI/banner
            Panel main = new Panel();
            main.Size = new Size(824, 637);
            main.Dock = DockStyle.Fill;
            main.BackColor = Theme.BgMain;
            main.Padding = new Padding(16, 12, 16, 12);

            TableLayoutPanel mainLayout = new TableLayoutPanel();
            mainLayout.Dock = DockStyle.Fill;
            mainLayout.ColumnCount = 1;
            mainLayout.RowCount = 6;
            mainLayout.BackColor = Color.Transparent;
            mainLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f));
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 128f)); // header
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 84f));  // action
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 100f));  // metrics
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100f));  // chart
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 44f));  // diagBar
            mainLayout.RowStyles.Add(new RowStyle(SizeType.Absolute, 96f));  // log

            // Card Superior: Jogo selecionado + configuracoes rapidas
            RoundedPanel cardHeader = new RoundedPanel();
            cardHeader.Size = new Size(788, 120);
            cardHeader.Dock = DockStyle.Fill;
            cardHeader.Margin = new Padding(0, 0, 0, 8);

            _lblGameTitle = new Label();
            _lblGameTitle.Text = "ARC Raiders";
            _lblGameTitle.Font = new Font("Segoe UI", 16f, FontStyle.Bold);
            _lblGameTitle.ForeColor = Theme.TextPrimary;
            _lblGameTitle.BackColor = Color.Transparent;
            _lblGameTitle.Location = new Point(18, 10);
            _lblGameTitle.Size = new Size(380, 32);
            cardHeader.Controls.Add(_lblGameTitle);

            _lblGameProcStatus = new Label();
            _lblGameProcStatus.Text = "PioneerGame.exe  •  Aguardando";
            _lblGameProcStatus.Font = new Font("Segoe UI", 8.3f, FontStyle.Regular);
            _lblGameProcStatus.ForeColor = Theme.TextSecondary;
            _lblGameProcStatus.BackColor = Color.Transparent;
            _lblGameProcStatus.Location = new Point(20, 44);
            _lblGameProcStatus.Size = new Size(740, 18);
            cardHeader.Controls.Add(_lblGameProcStatus);

            _btnLaunchGame = new NeonButton();
            _btnLaunchGame.Text = "Abrir Jogo";
            _btnLaunchGame.IsOutlined = true;
            _btnLaunchGame.FillColor = Theme.BgMain;
            _btnLaunchGame.BorderColor = Theme.AccentCyan;
            _btnLaunchGame.Size = new Size(100, 30);
            _btnLaunchGame.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnLaunchGame.Location = new Point(428, 14);
            _btnLaunchGame.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnLaunchGame.Click += BtnLaunchGame_Click;
            cardHeader.Controls.Add(_btnLaunchGame);

            _btnToggleOverlay = new NeonButton();
            _btnToggleOverlay.Text = "HUD In-Game";
            _btnToggleOverlay.IsOutlined = true;
            _btnToggleOverlay.FillColor = Theme.BgMain;
            _btnToggleOverlay.BorderColor = Theme.AccentGreen;
            _btnToggleOverlay.Size = new Size(110, 30);
            _btnToggleOverlay.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _btnToggleOverlay.Location = new Point(536, 14);
            _btnToggleOverlay.Font = new Font("Segoe UI", 8.2f, FontStyle.Bold);
            _btnToggleOverlay.Click += BtnToggleOverlay_Click;
            cardHeader.Controls.Add(_btnToggleOverlay);

            _chkClickThrough = new CheckBox();
            _chkClickThrough.Text = "Click-Through";
            _chkClickThrough.Checked = _config.OverlayClickThrough;
            _chkClickThrough.ForeColor = Theme.TextSecondary;
            _chkClickThrough.BackColor = Color.Transparent;
            _chkClickThrough.Font = new Font("Segoe UI", 7.8f, FontStyle.Regular);
            _chkClickThrough.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _chkClickThrough.Location = new Point(656, 18);
            _chkClickThrough.Size = new Size(118, 22);
            _chkClickThrough.CheckedChanged += delegate
            {
                _config.OverlayClickThrough = _chkClickThrough.Checked;
                ConfigStore.Save(_baseDir, _config);
                if (_overlay != null) _overlay.SetClickThrough(_config.OverlayClickThrough);
            };
            cardHeader.Controls.Add(_chkClickThrough);

            Label lRt = new Label();
            lRt.Text = "ROTA WIREGUARD";
            lRt.Font = new Font("Segoe UI", 7.2f, FontStyle.Bold);
            lRt.ForeColor = Theme.TextMuted;
            lRt.BackColor = Color.Transparent;
            lRt.Location = new Point(20, 68);
            lRt.Size = new Size(200, 14);
            cardHeader.Controls.Add(lRt);

            _cmbRoute = new ComboBox();
            _cmbRoute.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbRoute.DrawMode = DrawMode.OwnerDrawFixed;
            _cmbRoute.ItemHeight = 22;
            _cmbRoute.BackColor = Theme.BgInput;
            _cmbRoute.ForeColor = Theme.TextPrimary;
            _cmbRoute.FlatStyle = FlatStyle.Flat;
            _cmbRoute.Location = new Point(20, 84);
            _cmbRoute.Size = new Size(340, 26);
            _cmbRoute.DrawItem += DarkCombo_DrawItem;
            for (int i = 0; i < _routes.Count; i++) _cmbRoute.Items.Add(_routes[i]);
            _cmbRoute.SelectedIndexChanged += CmbRoute_SelectedIndexChanged;
            cardHeader.Controls.Add(_cmbRoute);

            Label lRg = new Label();
            lRg.Text = "REGIÃO MONITORADA (AO VIVO)";
            lRg.Font = new Font("Segoe UI", 7.2f, FontStyle.Bold);
            lRg.ForeColor = Theme.TextMuted;
            lRg.BackColor = Color.Transparent;
            lRg.Location = new Point(374, 68);
            lRg.Size = new Size(210, 14);
            cardHeader.Controls.Add(lRg);

            _cmbRegion = new ComboBox();
            _cmbRegion.DropDownStyle = ComboBoxStyle.DropDownList;
            _cmbRegion.DrawMode = DrawMode.OwnerDrawFixed;
            _cmbRegion.ItemHeight = 22;
            _cmbRegion.BackColor = Theme.BgInput;
            _cmbRegion.ForeColor = Theme.TextPrimary;
            _cmbRegion.FlatStyle = FlatStyle.Flat;
            _cmbRegion.Location = new Point(374, 84);
            _cmbRegion.Size = new Size(210, 26);
            _cmbRegion.DrawItem += DarkCombo_DrawItem;
            for (int i = 0; i < _regions.Count; i++) _cmbRegion.Items.Add(_regions[i]);
            _cmbRegion.SelectedIndexChanged += CmbRegion_SelectedIndexChanged;
            cardHeader.Controls.Add(_cmbRegion);

            _chkGameAuto = new CheckBox();
            _chkGameAuto.Text = "Auto-ativar ao abrir";
            _chkGameAuto.ForeColor = Theme.TextPrimary;
            _chkGameAuto.BackColor = Color.Transparent;
            _chkGameAuto.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _chkGameAuto.Location = new Point(598, 70);
            _chkGameAuto.Size = new Size(176, 20);
            _chkGameAuto.CheckedChanged += ChkGameAuto_CheckedChanged;
            cardHeader.Controls.Add(_chkGameAuto);

            _chkAutoMatch = new CheckBox();
            _chkAutoMatch.Text = "Auto-Rota na Partida";
            _chkAutoMatch.Checked = _config.AutoMatchRouting;
            _chkAutoMatch.ForeColor = Theme.AccentGreen;
            _chkAutoMatch.BackColor = Color.Transparent;
            _chkAutoMatch.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _chkAutoMatch.Location = new Point(598, 92);
            _chkAutoMatch.Size = new Size(176, 20);
            _chkAutoMatch.CheckedChanged += delegate
            {
                _config.AutoMatchRouting = _chkAutoMatch.Checked;
                ConfigStore.Save(_baseDir, _config);
                Log(_config.AutoMatchRouting
                    ? "Auto-Rota na Partida ATIVADA (detecta server real e escolhe o melhor túnel)."
                    : "Auto-Rota na Partida pausada (usando apenas o perfil selecionado).");
                if (!_config.AutoMatchRouting && _matchDetector != null)
                    _matchDetector.StopSniffer();
            };
            cardHeader.Controls.Add(_chkAutoMatch);

            mainLayout.Controls.Add(cardHeader, 0, 0);

            // Card Controle Principal (Botao gigante ATIVAR / DESATIVAR)
            RoundedPanel cardAction = new RoundedPanel();
            cardAction.Size = new Size(788, 76);
            cardAction.Dock = DockStyle.Fill;
            cardAction.Margin = new Padding(0, 0, 0, 8);

            _btnToggleTunnel = new NeonButton();
            _btnToggleTunnel.Text = "ATIVAR OTIMIZAÇÃO";
            _btnToggleTunnel.FillColor = Theme.AccentRed;
            _btnToggleTunnel.HoverColor = Color.FromArgb(255, 76, 102);
            _btnToggleTunnel.BorderColor = Theme.AccentRed;
            _btnToggleTunnel.Font = new Font("Segoe UI", 10.2f, FontStyle.Bold);
            _btnToggleTunnel.CornerRadius = 9;
            _btnToggleTunnel.Location = new Point(16, 15);
            _btnToggleTunnel.Size = new Size(236, 46);
            _btnToggleTunnel.Click += BtnToggleTunnel_Click;
            cardAction.Controls.Add(_btnToggleTunnel);

            _lblTunnelMeta = new Label();
            _lblTunnelMeta.Text = "TÚNEL DESATIVADO  •  CONEXÃO DIRETA PELO PROVEDOR";
            _lblTunnelMeta.Font = new Font("Segoe UI", 9.0f, FontStyle.Bold);
            _lblTunnelMeta.ForeColor = Theme.TextSecondary;
            _lblTunnelMeta.BackColor = Color.Transparent;
            _lblTunnelMeta.Location = new Point(268, 16);
            _lblTunnelMeta.Size = new Size(504, 22);
            cardAction.Controls.Add(_lblTunnelMeta);

            _lblExitIp = new Label();
            _lblExitIp.Text = "IP: verificando... • PoP: -";
            _lblExitIp.Font = new Font("Segoe UI", 8.0f, FontStyle.Regular);
            _lblExitIp.ForeColor = Theme.TextMuted;
            _lblExitIp.BackColor = Color.Transparent;
            _lblExitIp.Location = new Point(268, 40);
            _lblExitIp.Size = new Size(294, 20);
            cardAction.Controls.Add(_lblExitIp);

            _lblEndpoint = new Label();
            _lblEndpoint.Text = "Endpoint: 188.114.96.1:2408";
            _lblEndpoint.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _lblEndpoint.ForeColor = Theme.AccentCyan;
            _lblEndpoint.BackColor = Color.Transparent;
            _lblEndpoint.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            _lblEndpoint.Location = new Point(564, 40);
            _lblEndpoint.Size = new Size(212, 20);
            _lblEndpoint.TextAlign = ContentAlignment.MiddleRight;
            cardAction.Controls.Add(_lblEndpoint);

            mainLayout.Controls.Add(cardAction, 0, 1);

            // 4 Cards de Telemetria em Tempo Real
            TableLayoutPanel metricsGrid = new TableLayoutPanel();
            metricsGrid.ColumnCount = 4;
            metricsGrid.RowCount = 1;
            metricsGrid.Dock = DockStyle.Fill;
            metricsGrid.Margin = new Padding(-4, 0, -4, 6);
            metricsGrid.BackColor = Color.Transparent;
            for (int i = 0; i < 4; i++)
                metricsGrid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25f));

            _cardPing = new MetricCard();
            _cardPing.TitleText = "PING ATUAL";
            _cardPing.ValueText = "-- ms";
            _cardPing.SubText = "Aguardando...";
            _cardPing.Dock = DockStyle.Fill;
            _cardPing.Margin = new Padding(4, 0, 4, 0);
            metricsGrid.Controls.Add(_cardPing, 0, 0);

            _cardJitter = new MetricCard();
            _cardJitter.TitleText = "JITTER";
            _cardJitter.ValueText = "-- ms";
            _cardJitter.SubText = "Estabilidade";
            _cardJitter.Dock = DockStyle.Fill;
            _cardJitter.Margin = new Padding(4, 0, 4, 0);
            metricsGrid.Controls.Add(_cardJitter, 1, 0);

            _cardStats = new MetricCard();
            _cardStats.TitleText = "MÍN / MÉD / MÁX";
            _cardStats.ValueText = "--";
            _cardStats.ValueColor = Theme.AccentCyan;
            _cardStats.SubText = "Últimos 60s";
            _cardStats.Dock = DockStyle.Fill;
            _cardStats.Margin = new Padding(4, 0, 4, 0);
            metricsGrid.Controls.Add(_cardStats, 2, 0);
            foreach (Control c in _cardStats.Controls)
            {
                if (c is Label && ((Label)c).Font.Size > 14f)
                    ((Label)c).Font = new Font("Segoe UI", 12.2f, FontStyle.Bold);
            }

            _cardLoss = new MetricCard();
            _cardLoss.TitleText = "PERDA";
            _cardLoss.ValueText = "0.0%";
            _cardLoss.ValueColor = Theme.AccentGreen;
            _cardLoss.SubText = "Timeouts (60s)";
            _cardLoss.Dock = DockStyle.Fill;
            _cardLoss.Margin = new Padding(4, 0, 4, 0);
            metricsGrid.Controls.Add(_cardLoss, 3, 0);

            mainLayout.Controls.Add(metricsGrid, 0, 2);

            // Grafico em tempo real
            _chart = new LivePingChart();
            _chart.Dock = DockStyle.Fill;
            _chart.Margin = new Padding(0, 2, 0, 6);
            mainLayout.Controls.Add(_chart, 0, 3);

            // Barra de ferramentas de diagnostico
            Panel diagBar = new Panel();
            diagBar.Size = new Size(788, 38);
            diagBar.Dock = DockStyle.Fill;
            diagBar.Margin = new Padding(0, 0, 0, 6);
            diagBar.BackColor = Color.Transparent;

            _btnBench = new NeonButton();
            _btnBench.Text = "OFF vs ON";
            _btnBench.IsOutlined = true;
            _btnBench.FillColor = Theme.BgCard;
            _btnBench.BorderColor = Theme.AccentAmber;
            _btnBench.TextColor = Theme.AccentAmber;
            _btnBench.Size = new Size(92, 34);
            _btnBench.Location = new Point(0, 2);
            _btnBench.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _btnBench.Click += BtnBench_Click;
            diagBar.Controls.Add(_btnBench);

            _btnOptimize = new NeonButton();
            _btnOptimize.Text = "Otimizar Rota";
            _btnOptimize.IsOutlined = true;
            _btnOptimize.FillColor = Theme.BgCard;
            _btnOptimize.BorderColor = Theme.AccentCyan;
            _btnOptimize.TextColor = Theme.AccentCyan;
            _btnOptimize.Size = new Size(112, 34);
            _btnOptimize.Location = new Point(98, 2);
            _btnOptimize.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _btnOptimize.Click += BtnOptimize_Click;
            diagBar.Controls.Add(_btnOptimize);

            _btnCalibrate = new NeonButton();
            _btnCalibrate.Text = "Calibrar Auto";
            _btnCalibrate.IsOutlined = true;
            _btnCalibrate.FillColor = Theme.BgCard;
            _btnCalibrate.BorderColor = Theme.AccentGreen;
            _btnCalibrate.TextColor = Theme.AccentGreen;
            _btnCalibrate.Size = new Size(106, 34);
            _btnCalibrate.Location = new Point(216, 2);
            _btnCalibrate.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _btnCalibrate.Click += BtnCalibrate_Click;
            diagBar.Controls.Add(_btnCalibrate);

            _btnServers = new NeonButton();
            _btnServers.Text = FormatServersButtonText();
            _btnServers.IsOutlined = true;
            _btnServers.FillColor = Theme.BgCard;
            _btnServers.BorderColor = Theme.BorderBright;
            _btnServers.TextColor = Theme.TextPrimary;
            _btnServers.Size = new Size(116, 34);
            _btnServers.Location = new Point(328, 2);
            _btnServers.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            _btnServers.Click += BtnServers_Click;
            diagBar.Controls.Add(_btnServers);

            _lblDiagResult = new Label();
            _lblDiagResult.Text = "";
            _lblDiagResult.Font = new Font("Segoe UI", 7.8f, FontStyle.Bold);
            _lblDiagResult.ForeColor = Theme.AccentGreen;
            _lblDiagResult.Location = new Point(452, 2);
            _lblDiagResult.Size = new Size(254, 34);
            _lblDiagResult.AutoEllipsis = true;
            _lblDiagResult.TextAlign = ContentAlignment.MiddleLeft;
            _lblDiagResult.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
            diagBar.Controls.Add(_lblDiagResult);

            NeonButton btnTray = new NeonButton();
            btnTray.Text = "Bandeja";
            btnTray.IsOutlined = true;
            btnTray.FillColor = Theme.BgCard;
            btnTray.BorderColor = Theme.BorderBright;
            btnTray.TextColor = Theme.TextSecondary;
            btnTray.Size = new Size(76, 34);
            btnTray.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            btnTray.Location = new Point(712, 2);
            btnTray.Font = new Font("Segoe UI", 8.0f, FontStyle.Bold);
            btnTray.Click += delegate { HideToTray(); };
            diagBar.Controls.Add(btnTray);

            mainLayout.Controls.Add(diagBar, 0, 4);

            // Log compacto
            _txtLog = new TextBox();
            _txtLog.Multiline = true;
            _txtLog.ReadOnly = true;
            _txtLog.ScrollBars = ScrollBars.Vertical;
            _txtLog.Dock = DockStyle.Fill;
            _txtLog.Margin = new Padding(0);
            _txtLog.BackColor = Theme.BgInput;
            _txtLog.ForeColor = Theme.TextSecondary;
            _txtLog.BorderStyle = BorderStyle.FixedSingle;
            _txtLog.Font = new Font("Consolas", 8.1f);
            mainLayout.Controls.Add(_txtLog, 0, 5);

            main.Controls.Add(mainLayout);

            // Ordem de docking (Fill por ultimo!)
            Controls.Add(main);
            Controls.Add(sidebar);
            Controls.Add(_bannerPanel);
        }

        public void RenderPreviewSnapshots(string mainOutPath, string overlayOutPath)
        {
            // Popula amostras demonstrativas apenas para inspecao visual em DrawToBitmap
            double[] demo = new double[] { 121.4, 120.2, 122.0, 119.5, 119.8, 120.6, 119.1, 121.0, 120.3, 119.4, 120.0, 118.9, 119.7, 120.8, 119.2, 119.9 };
            _chart.ClearSamples();
            _chart.BaselineOffMs = 136.5;
            for (int i = 0; i < demo.Length; i++)
                _chart.AddSample(new PingSample(demo[i], true));
            _cardPing.ValueText = "119.9 ms";
            _cardPing.SubText = "Via túnel WireGuard";
            _cardJitter.ValueText = "0.8 ms";
            _cardStats.ValueText = "119/120/122";
            _cardLoss.ValueText = "0.0%";
            _lblDiagResult.Text = "OFF: 136.5ms → ON: 119.9ms | -16.6 ms (MELHOR)";
            _lblDiagResult.ForeColor = Theme.AccentGreen;

            _forceExit = true;
            Opacity = 0.01;
            Show();
            PerformLayout();
            Refresh();
            Application.DoEvents();
            using (Bitmap bmp = new Bitmap(Width, Height))
            {
                DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                bmp.Save(mainOutPath, System.Drawing.Imaging.ImageFormat.Png);
            }
            Hide();

            double[] spVals = new double[] { 123, 121, 124, 120, 119.5, 120.2, 119.8, 121.1, 120.4, 119.9, 119.2, 119.7 };
            for (int i = 0; i < spVals.Length; i++)
                _overlay.UpdateTelemetry("ARC Raiders", "NA-VA", true, true, spVals[i], 0.8, 0.0, "AUTO");
            _overlay.CreateControl();
            using (Bitmap obmp = new Bitmap(_overlay.Width, _overlay.Height))
            {
                _overlay.DrawToBitmap(obmp, new Rectangle(0, 0, _overlay.Width, _overlay.Height));
                obmp.Save(overlayOutPath, System.Drawing.Imaging.ImageFormat.Png);
            }
        }

        private void InitOverlay()
        {
            _overlay = new OverlayForm();
            _overlay.Location = new Point(Math.Max(0, _config.OverlayX), Math.Max(0, _config.OverlayY));
            _overlay.SetClickThrough(_config.OverlayClickThrough);
            _overlay.OverlayClosedByUser += delegate
            {
                _config.ShowOverlay = false;
                ConfigStore.Save(_baseDir, _config);
                UpdateOverlayButtonText();
            };
            _overlay.PositionChanged += delegate
            {
                _config.OverlayX = _overlay.Location.X;
                _config.OverlayY = _overlay.Location.Y;
                ConfigStore.Save(_baseDir, _config);
            };
            if (_config.ShowOverlay)
            {
                _overlay.Show();
            }
            UpdateOverlayButtonText();
        }

        private void InitTray()
        {
            _trayIcon = new NotifyIcon();
            _trayIcon.Text = "LAGFREE — Gaming Route Optimizer";
            if (Icon != null) _trayIcon.Icon = Icon;
            _trayIcon.Visible = true;

            ContextMenu menu = new ContextMenu();
            menu.MenuItems.Add("Abrir LAGFREE", delegate { RestoreFromTray(); });
            menu.MenuItems.Add("Mostrar / Ocultar HUD In-Game", delegate { ToggleOverlay(); });
            menu.MenuItems.Add("-");
            menu.MenuItems.Add("Desativar Túnel e Sair", delegate
            {
                _forceExit = true;
                Close();
            });
            _trayIcon.ContextMenu = menu;
            _trayIcon.DoubleClick += delegate { RestoreFromTray(); };
        }

        private void InitTimers()
        {
            _pingTimer = new Timer();
            _pingTimer.Interval = 1000;
            _pingTimer.Tick += PingTimer_Tick;
            _pingTimer.Start();

            _monitorTimer = new Timer();
            _monitorTimer.Interval = 2000;
            _monitorTimer.Tick += MonitorTimer_Tick;
            _monitorTimer.Start();

            _traceTimer = new Timer();
            _traceTimer.Interval = 8000;
            _traceTimer.Tick += delegate { RefreshTraceAndTunnelStatus(); };
            _traceTimer.Start();

            // Primeira leitura imediata
            RefreshTraceAndTunnelStatus();
            PingTimer_Tick(null, EventArgs.Empty);
        }

        private void RefreshBanner()
        {
            bool hasConfs = NetworkEngine.HasAnyConfFile(_configsDir);
            bool wg = NetworkEngine.IsWireGuardInstalled();
            bool perAppAvail = PerAppTunnel.IsAvailable(_baseDir);
            bool admin = NetworkEngine.IsAdministrator();
            _lastWgInstalled = wg;

            if (!hasConfs)
            {
                _bannerPanel.BackColor = Color.FromArgb(62, 36, 12);
                _lblBanner.ForeColor = Theme.AccentAmber;
                _lblBanner.Text = "Nenhuma chave Cloudflare WARP encontrada — clique ao lado para gerar sua conta gratuita exclusiva.";
                _btnBannerAction.Text = "Gerar Chaves WARP (1 clique)";
                _btnBannerAction.FillColor = Theme.AccentAmber;
                _btnBannerAction.BorderColor = Theme.AccentAmber;
                _btnBannerAction.TextColor = Color.FromArgb(16, 16, 16);
                _bannerPanel.Visible = true;
                return;
            }

            if (_config.PerAppRoutingOnly && perAppAvail)
            {
                if (!admin)
                {
                    _bannerPanel.BackColor = Color.FromArgb(46, 22, 30);
                    _lblBanner.ForeColor = Color.FromArgb(255, 140, 155);
                    _lblBanner.Text = "Modo Monitor (sem Administrador) — gráficos e testes funcionam; para isolar a rota só no jogo reinicie como Admin.";
                    _btnBannerAction.Text = "Reiniciar como Admin";
                    _btnBannerAction.FillColor = Theme.AccentRed;
                    _btnBannerAction.BorderColor = Theme.AccentRed;
                    _btnBannerAction.TextColor = Theme.TextPrimary;
                    _bannerPanel.Visible = true;
                }
                else
                {
                    _bannerPanel.Visible = false;
                }
                return;
            }

            if (!wg)
            {
                _bannerPanel.BackColor = Color.FromArgb(62, 36, 12);
                _lblBanner.ForeColor = Theme.AccentAmber;
                _lblBanner.Text = "WireGuard oficial não instalado — clique ao lado para instalar em 1 clique (seguro contra anti-cheat).";
                _btnBannerAction.Text = "Instalar WireGuard (1 clique)";
                _btnBannerAction.FillColor = Theme.AccentAmber;
                _btnBannerAction.BorderColor = Theme.AccentAmber;
                _btnBannerAction.TextColor = Color.FromArgb(16, 16, 16);
                _bannerPanel.Visible = true;
            }
            else if (!admin)
            {
                _bannerPanel.BackColor = Color.FromArgb(46, 22, 30);
                _lblBanner.ForeColor = Color.FromArgb(255, 140, 155);
                _lblBanner.Text = "Modo Monitor (sem Administrador) — gráficos e testes funcionam; para ligar/desligar o túnel reinicie como Admin.";
                _btnBannerAction.Text = "Reiniciar como Admin";
                _btnBannerAction.FillColor = Theme.AccentRed;
                _btnBannerAction.BorderColor = Theme.AccentRed;
                _btnBannerAction.TextColor = Theme.TextPrimary;
                _bannerPanel.Visible = true;
            }
            else
            {
                _bannerPanel.Visible = false;
            }
        }

        private async void BtnBannerAction_Click(object sender, EventArgs e)
        {
            if (!NetworkEngine.HasAnyConfFile(_configsDir))
            {
                _btnBannerAction.Enabled = false;
                _btnBannerAction.Text = "Gerando chaves...";
                try
                {
                    await NetworkEngine.ProvisionWarpAccountAndConfigsAsync(_baseDir, delegate(string msg)
                    {
                        if (!IsDisposed && IsHandleCreated)
                        {
                            try { BeginInvoke(new Action(delegate { Log(msg); })); } catch { }
                        }
                    });
                    if (IsDisposed) return;
                    _routes = Catalog.LoadRoutes(_configsDir);
                    _cmbRoute.Items.Clear();
                    for (int i = 0; i < _routes.Count; i++) _cmbRoute.Items.Add(_routes[i]);
                    LoadSelectedGameIntoUI();
                    Log("Chaves WARP e 6 perfis de rota gerados com sucesso!");
                    RefreshBanner();
                }
                catch (Exception ex)
                {
                    if (!IsDisposed)
                    {
                        Log("ERRO ao gerar chaves WARP: " + ex.Message);
                        MessageBox.Show(this, "Não foi possível gerar as chaves Cloudflare WARP:\n\n" + ex.Message, "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
                        RefreshBanner();
                    }
                }
                finally
                {
                    if (!IsDisposed) _btnBannerAction.Enabled = true;
                }
                return;
            }

            bool usePerApp = _config.PerAppRoutingOnly && PerAppTunnel.IsAvailable(_baseDir);
            if (!usePerApp && !NetworkEngine.IsWireGuardInstalled())
            {
                Log("Abrindo instalador oficial do WireGuard...");
                if (!NetworkEngine.LaunchWireGuardInstaller(_baseDir))
                {
                    MessageBox.Show(this, "Instalador não encontrado em downloads\\wireguard-installer.exe.", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            else if (!NetworkEngine.IsAdministrator())
            {
                try
                {
                    Program.ReleaseSingletonMutex();
                    ProcessStartInfo psi = new ProcessStartInfo();
                    psi.FileName = Application.ExecutablePath;
                    psi.Arguments = "--no-elevate --restarting";
                    psi.UseShellExecute = true;
                    psi.Verb = "runas";
                    Process.Start(psi);
                    _forceExit = true;
                    Close();
                }
                catch
                {
                    try { Program.TryAcquireSingleton(1000); } catch { }
                    Log("Elevação UAC cancelada pelo usuário.");
                }
            }
        }

        private void RefreshGameList()
        {
            _suppressSelectionEvents = true;
            int selIdx = -1;
            _lstGames.Items.Clear();
            for (int i = 0; i < _config.Games.Count; i++)
            {
                GameEntry g = _config.Games[i];
                _lstGames.Items.Add(g);
                if (string.Equals(g.Id, _config.SelectedGameId, StringComparison.OrdinalIgnoreCase))
                    selIdx = i;
            }
            if (selIdx < 0 && _lstGames.Items.Count > 0) selIdx = 0;
            if (selIdx >= 0)
            {
                _lstGames.SelectedIndex = selIdx;
                _selectedGame = _config.Games[selIdx];
            }
            else
            {
                _selectedGame = null;
            }
            _suppressSelectionEvents = false;
        }

        private void LstGames_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _lstGames.Items.Count) return;
            GameEntry g = (GameEntry)_lstGames.Items[e.Index];
            bool selected = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            string cleanProc = (g.ProcessName ?? "").Trim();
            if (cleanProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                cleanProc = cleanProc.Substring(0, cleanProc.Length - 4);
            bool running = !string.IsNullOrEmpty(cleanProc) && _runningProcs.Contains(cleanProc);
            RegionTarget rg = Catalog.FindRegion(g.RegionId);

            Graphics gfx = e.Graphics;
            gfx.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            Rectangle r = new Rectangle(e.Bounds.X + 2, e.Bounds.Y + 2, e.Bounds.Width - 4, e.Bounds.Height - 4);

            Color bg = selected ? Color.FromArgb(35, 42, 60) : Theme.BgCard;
            using (System.Drawing.Drawing2D.GraphicsPath path = Theme.CreateRoundedRect(r, 7))
            using (SolidBrush br = new SolidBrush(bg))
            {
                gfx.FillPath(br, path);
                if (selected)
                {
                    using (Pen bp = new Pen(Theme.AccentRed, 1.3f))
                        gfx.DrawPath(bp, path);
                }
            }

            if (selected)
            {
                using (SolidBrush bar = new SolidBrush(Theme.AccentRed))
                    gfx.FillRectangle(bar, r.X + 2, r.Y + 10, 3, r.Height - 20);
            }

            using (Font fName = new Font("Segoe UI", 9.5f, FontStyle.Bold))
            {
                Rectangle nameRect = new Rectangle(r.X + 12, r.Y + 6, r.Width - (running ? 84 : 20), 22);
                TextRenderer.DrawText(gfx, g.Name, fName, nameRect, Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }

            if (running)
            {
                Rectangle badge = new Rectangle(r.Right - 72, r.Y + 8, 64, 17);
                using (System.Drawing.Drawing2D.GraphicsPath bp = Theme.CreateRoundedRect(badge, 5))
                using (SolidBrush bb = new SolidBrush(Color.FromArgb(45, 0, 229, 160)))
                    gfx.FillPath(bb, bp);
                using (Font fB = new Font("Segoe UI", 6.5f, FontStyle.Bold))
                    TextRenderer.DrawText(gfx, "RODANDO", fB, badge, Theme.AccentGreen, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }

            string sub = string.Format("{0}  •  {1}{2}", rg.ShortName, g.AutoActivate ? "AUTO" : "MANUAL", "");
            using (Font fSub = new Font("Segoe UI", 7.8f, FontStyle.Regular))
            {
                Rectangle subRect = new Rectangle(r.X + 12, r.Y + 28, r.Width - 20, 18);
                TextRenderer.DrawText(gfx, sub, fSub, subRect, Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private void LstGames_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressSelectionEvents) return;
            if (_lstGames.SelectedItem is GameEntry)
            {
                _selectedGame = (GameEntry)_lstGames.SelectedItem;
                _config.SelectedGameId = _selectedGame.Id;
                _autoCooldownUntil = DateTime.MinValue;
                ConfigStore.Save(_baseDir, _config);
                _chart.BaselineOffMs = -1;
                _chart.ClearSamples();
                _lblDiagResult.Text = "";
                LoadSelectedGameIntoUI();
                if (_perAppOn && !string.Equals(PerAppTunnel.ActiveGameId, _selectedGame.Id, StringComparison.OrdinalIgnoreCase))
                {
                    Log("Aviso: o túnel isolado está ativo para '" + PerAppTunnel.ActiveGameName + "'. Desative e ative para isolar '" + _selectedGame.Name + "'.");
                }
            }
        }

        private void LoadSelectedGameIntoUI()
        {
            _suppressSelectionEvents = true;
            if (_selectedGame == null)
            {
                _lblGameTitle.Text = "Nenhum jogo selecionado";
                _lblGameProcStatus.Text = "Clique em '+ Adicionar Jogo' ou 'Escanear'";
                _btnLaunchGame.Enabled = false;
                _chkGameAuto.Enabled = false;
                _cmbRoute.Enabled = false;
                _cmbRegion.Enabled = false;
                _suppressSelectionEvents = false;
                return;
            }

            _btnLaunchGame.Enabled = !string.IsNullOrEmpty(_selectedGame.SteamAppId) || !string.IsNullOrEmpty(_selectedGame.ExePath);
            _chkGameAuto.Enabled = true;
            _cmbRoute.Enabled = true;
            _cmbRegion.Enabled = true;

            _lblGameTitle.Text = _selectedGame.Name;
            _chkGameAuto.Checked = _selectedGame.AutoActivate;

            for (int i = 0; i < _routes.Count; i++)
            {
                if (string.Equals(_routes[i].FileName, _selectedGame.RouteFile, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbRoute.SelectedIndex = i;
                    break;
                }
            }
            for (int i = 0; i < _regions.Count; i++)
            {
                if (string.Equals(_regions[i].Id, _selectedGame.RegionId, StringComparison.OrdinalIgnoreCase))
                {
                    _cmbRegion.SelectedIndex = i;
                    break;
                }
            }

            UpdateSelectedGameEndpointLabel();
            UpdateSelectedGameProcLabel();
            _suppressSelectionEvents = false;
        }

        private void UpdateSelectedGameEndpointLabel()
        {
            if (_selectedGame == null) return;
            string path = Path.Combine(_configsDir, _selectedGame.RouteFile);
            string ep = NetworkEngine.ReadEndpointFromConf(path);
            if (_perAppOn)
                _lblEndpoint.Text = "Jogo: " + SmartRouter.FormatServerDisplay(PerAppTunnel.ActiveEndpoint);
            else
                _lblEndpoint.Text = "Endpoint: " + ep;

            RegionTarget rg = Catalog.FindRegion(_selectedGame.RegionId);
            if (_lastDetectedServer != null && _lastDetectedServer.Endpoint != null && _lastDetectedServer.IsMatchTraffic)
            {
                ObservedEndpoint mep = _lastDetectedServer.Endpoint;
                string gLoc = (_lastDetectedServer.Geo != null && _lastDetectedServer.Geo.Ok)
                    ? string.Format("{0}, {1} • {2}", _lastDetectedServer.Geo.City, _lastDetectedServer.Geo.CountryCode, _lastDetectedServer.Geo.RegionShortName)
                    : rg.ShortName;
                _chart.HeaderLabel = string.Format("PARTIDA AO VIVO — {0}:{1} ({2} • {3})", mep.Ip, mep.Port, mep.Protocol, gLoc);
            }
            else
            {
                _chart.HeaderLabel = string.Format("LATÊNCIA EM TEMPO REAL — {0} ({1})", rg.Name.ToUpper(), rg.ProbeHost);
            }
            _chart.Invalidate();
        }

        private static string ShortenCloudName(string isp, string org)
        {
            string s = (org + " " + isp).ToLowerInvariant();
            if (s.Contains("google")) return "Google Cloud";
            if (s.Contains("amazon") || s.Contains("aws")) return "AWS";
            if (s.Contains("microsoft") || s.Contains("azure")) return "Azure";
            if (s.Contains("cloudflare")) return "Cloudflare";
            if (s.Contains("valve")) return "Valve";
            if (s.Contains("oracle")) return "Oracle Cloud";
            return "";
        }

        private void UpdateSelectedGameProcLabel()
        {
            UpdateSelectedGameProcLabel(null);
        }

        private void UpdateSelectedGameProcLabel(RunningGameNetInfo precomputed)
        {
            if (_selectedGame == null) return;
            RunningGameNetInfo ni = precomputed ?? NetworkEngine.GetRunningGameNetworkInfo(_selectedGame.ProcessName);
            if (ni.IsRunning)
            {
                if (_lastDetectedServer != null && _lastDetectedServer.Endpoint != null)
                {
                    ObservedEndpoint ep = _lastDetectedServer.Endpoint;
                    string kind = _lastDetectedServer.IsMatchTraffic ? "PARTIDA AO VIVO" : "Lobby";
                    string geoTxt = "";
                    if (_lastDetectedServer.Geo != null && _lastDetectedServer.Geo.Ok)
                    {
                        string city = string.IsNullOrEmpty(_lastDetectedServer.Geo.City) ? _lastDetectedServer.Geo.CountryCode : (_lastDetectedServer.Geo.City + ", " + _lastDetectedServer.Geo.CountryCode);
                        string cloud = ShortenCloudName(_lastDetectedServer.Geo.Isp, _lastDetectedServer.Geo.Org);
                        geoTxt = string.IsNullOrEmpty(cloud)
                            ? string.Format(" • {0} ({1})", city, _lastDetectedServer.Geo.RegionShortName)
                            : string.Format(" • {0} ({1}) • {2}", city, _lastDetectedServer.Geo.RegionShortName, cloud);
                    }
                    string rateTxt = "";
                    if (_lastDetectedServer.UsingEtw && ep.Packets > 0 && _lastDetectedServer.IsMatchTraffic)
                    {
                        int pps = Math.Max(1, (int)Math.Round(ep.Packets / 6.0));
                        rateTxt = string.Format(" • {0} pkt/s", pps);
                    }
                    _lblGameProcStatus.Text = string.Format("{0}: {1}:{2} ({3}){4}{5}", kind, ep.Ip, ep.Port, ep.Protocol, geoTxt, rateTxt);
                    _lblGameProcStatus.ForeColor = _lastDetectedServer.IsMatchTraffic ? Theme.AccentGreen : Theme.AccentCyan;
                    UpdateSelectedGameEndpointLabel();
                }
                else
                {
                    string mode = (_matchDetector != null && _matchDetector.IsEtwActive) ? "ETW ativo" : "TCP monitor";
                    int tcpCnt = _lastDetectedServer != null ? _lastDetectedServer.ActiveTcpSockets : ni.TcpConnections;
                    int udpCnt = _lastDetectedServer != null ? _lastDetectedServer.ActiveUdpSockets : ni.UdpEndpoints;
                    _lblGameProcStatus.Text = string.Format("{0}.exe  •  EM EXECUÇÃO (PID {1})  •  {2} | TCP: {3} | UDP: {4}", _selectedGame.ProcessName, ni.Pid, mode, tcpCnt, udpCnt);
                    _lblGameProcStatus.ForeColor = Theme.AccentGreen;
                }
            }
            else
            {
                _lblGameProcStatus.Text = string.Format("{0}.exe  •  Aguardando iniciar", _selectedGame.ProcessName);
                _lblGameProcStatus.ForeColor = Theme.TextSecondary;
            }
        }

        private void CmbRoute_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressSelectionEvents || _selectedGame == null) return;
            if (_cmbRoute.SelectedItem is RouteProfile)
            {
                RouteProfile rp = (RouteProfile)_cmbRoute.SelectedItem;
                _selectedGame.RouteFile = rp.FileName;
                _autoCooldownUntil = DateTime.MinValue;
                ConfigStore.Save(_baseDir, _config);
                UpdateSelectedGameEndpointLabel();
                string note = _tunnelOn ? " (Desative e ative novamente para aplicar a nova rota no túnel ativo.)" : "";
                Log("Rota de '" + _selectedGame.Name + "' alterada para: " + rp.FileName + note);
            }
        }

        private void CmbRegion_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_suppressSelectionEvents || _selectedGame == null) return;
            if (_cmbRegion.SelectedItem is RegionTarget)
            {
                RegionTarget rg = (RegionTarget)_cmbRegion.SelectedItem;
                _selectedGame.RegionId = rg.Id;
                ConfigStore.Save(_baseDir, _config);
                NetworkEngine.ResetSocks5ProbeSession();
                _chart.BaselineOffMs = -1;
                _chart.ClearSamples();
                UpdateSelectedGameEndpointLabel();
                Log("Região monitorada de '" + _selectedGame.Name + "' alterada para: " + rg.Name);
            }
        }

        private void ChkGameAuto_CheckedChanged(object sender, EventArgs e)
        {
            if (_suppressSelectionEvents || _selectedGame == null) return;
            _selectedGame.AutoActivate = _chkGameAuto.Checked;
            ConfigStore.Save(_baseDir, _config);
            _lstGames.Invalidate();
        }

        private void BtnAddGame_Click(object sender, EventArgs e)
        {
            using (AddGameDialog dlg = new AddGameDialog(_routes, _regions, null))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK && dlg.ResultGame != null)
                {
                    _config.Games.Add(dlg.ResultGame);
                    _config.SelectedGameId = dlg.ResultGame.Id;
                    ConfigStore.Save(_baseDir, _config);
                    RefreshGameList();
                    LoadSelectedGameIntoUI();
                    Log("Jogo adicionado: " + dlg.ResultGame.Name + " (" + dlg.ResultGame.ProcessName + ".exe)");
                }
            }
        }

        private void BtnEditGame_Click(object sender, EventArgs e)
        {
            if (_selectedGame == null) return;
            using (AddGameDialog dlg = new AddGameDialog(_routes, _regions, _selectedGame))
            {
                if (dlg.ShowDialog(this) == DialogResult.OK)
                {
                    ConfigStore.Save(_baseDir, _config);
                    RefreshGameList();
                    LoadSelectedGameIntoUI();
                    Log("Jogo atualizado: " + _selectedGame.Name);
                }
            }
        }

        private void BtnRemoveGame_Click(object sender, EventArgs e)
        {
            if (_selectedGame == null) return;
            if (MessageBox.Show(this, "Remover '" + _selectedGame.Name + "' da lista?", "LAGFREE", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                string removed = _selectedGame.Name;
                _config.Games.Remove(_selectedGame);
                _config.SelectedGameId = _config.Games.Count > 0 ? _config.Games[0].Id : "";
                ConfigStore.Save(_baseDir, _config);
                RefreshGameList();
                LoadSelectedGameIntoUI();
                Log("Jogo removido: " + removed);
            }
        }

        private void BtnScan_Click(object sender, EventArgs e)
        {
            List<GameEntry> scanned = NetworkEngine.ScanInstalledGames();
            int added = 0;
            for (int i = 0; i < scanned.Count; i++)
            {
                bool exists = false;
                for (int j = 0; j < _config.Games.Count; j++)
                {
                    if (string.Equals(_config.Games[j].ProcessName, scanned[i].ProcessName, StringComparison.OrdinalIgnoreCase))
                    {
                        exists = true;
                        break;
                    }
                }
                if (!exists)
                {
                    _config.Games.Add(scanned[i]);
                    added++;
                }
            }
            if (added > 0)
            {
                ConfigStore.Save(_baseDir, _config);
                RefreshGameList();
                LoadSelectedGameIntoUI();
            }
            Log("Scanner concluído: " + added + " novo(s) jogo(s) adicionado(s).");
        }

        private void BtnLaunchGame_Click(object sender, EventArgs e)
        {
            if (_selectedGame == null) return;
            try
            {
                if (!string.IsNullOrEmpty(_selectedGame.SteamAppId))
                {
                    Process.Start("steam://rungameid/" + _selectedGame.SteamAppId);
                    Log("Abrindo " + _selectedGame.Name + " pela Steam...");
                }
                else if (!string.IsNullOrEmpty(_selectedGame.ExePath) && File.Exists(_selectedGame.ExePath))
                {
                    Process.Start(_selectedGame.ExePath);
                    Log("Abrindo " + _selectedGame.ExePath + "...");
                }
            }
            catch (Exception ex)
            {
                Log("Erro ao abrir jogo: " + ex.Message);
            }
        }

        private void BtnToggleOverlay_Click(object sender, EventArgs e)
        {
            ToggleOverlay();
        }

        private void ToggleOverlay()
        {
            _config.ShowOverlay = !_config.ShowOverlay;
            ConfigStore.Save(_baseDir, _config);
            if (_config.ShowOverlay) _overlay.Show();
            else _overlay.Hide();
            UpdateOverlayButtonText();
        }

        private void UpdateOverlayButtonText()
        {
            _btnToggleOverlay.Text = _config.ShowOverlay ? "Ocultar HUD" : "HUD In-Game";
            _btnToggleOverlay.BorderColor = _config.ShowOverlay ? Theme.AccentRed : Theme.AccentGreen;
        }

        private async void BtnToggleTunnel_Click(object sender, EventArgs e)
        {
            if (_isBusy) return;
            bool usePerApp = _config.PerAppRoutingOnly && PerAppTunnel.IsAvailable(_baseDir);
            if (!usePerApp && !NetworkEngine.IsWireGuardInstalled())
            {
                BtnBannerAction_Click(sender, e);
                return;
            }
            if (!NetworkEngine.IsAdministrator())
            {
                BtnBannerAction_Click(sender, e);
                return;
            }

            _isBusy = true;
            _autoCooldownUntil = DateTime.MinValue;
            _btnToggleTunnel.Enabled = false;
            try
            {
                if (_tunnelOn)
                {
                    _btnToggleTunnel.Text = "DESATIVANDO...";
                    Log("Desativando otimização de rota...");
                    if (PerAppTunnel.IsRunning) PerAppTunnel.Stop();
                    await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);
                    _autoActivatedForGameId = "";

                    // Se houver jogo auto-ativavel rodando, pausar auto-ativacao ate fechar ou ligar manualmente
                    GameEntry runningAuto = FindRunningAutoGame();
                    if (runningAuto != null)
                    {
                        _manualOffForGameId = runningAuto.Id;
                        Log("Túnel desativado manualmente. Auto-monitor pausado para '" + runningAuto.Name + "' até o jogo fechar ou ativação manual.");
                    }
                    else if (_selectedGame != null)
                    {
                        _manualOffForGameId = _selectedGame.Id;
                        Log("Túnel desativado. Sua internet voltou 100% direta.");
                    }
                    else
                    {
                        Log("Túnel desativado. Sua internet voltou 100% direta.");
                    }
                }
                else
                {
                    if (_selectedGame == null)
                    {
                        Log("Selecione ou adicione um jogo primeiro.");
                        return;
                    }
                    _manualOffForGameId = "";
                    string confPath = Path.Combine(_configsDir, _selectedGame.RouteFile);
                    _btnToggleTunnel.Text = "ATIVANDO...";

                    if (usePerApp)
                    {
                        await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);
                        string ep = NetworkEngine.ReadEndpointFromConf(confPath);
                        if (string.IsNullOrEmpty(ep) || ep == "-") ep = "188.114.96.1:2408";
                        Log("Ativando rota SOMENTE NO JOGO (" + _selectedGame.ProcessName + ".exe → " + ep + ")...");
                        await PerAppTunnel.StartAsync(_baseDir, _selectedGame, ep, true);
                        Log("OK! Somente " + _selectedGame.ProcessName + ".exe passa pelo túnel. Windows, Chrome e Discord seguem 100% diretos!");
                    }
                    else
                    {
                        PerAppTunnel.Stop();
                        Log("Ativando túnel oficial WireGuard (" + _selectedGame.RouteFile + ")...");
                        string name = await NetworkEngine.ActivateTunnelAsync(_configsDir, confPath);
                        Log("Túnel ATIVO: " + name);
                    }
                }
            }
            catch (Exception ex)
            {
                Log("ERRO no túnel: " + ex.Message);
                MessageBox.Show(this, ex.Message, "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            finally
            {
                _isBusy = false;
                _btnToggleTunnel.Enabled = true;
                RefreshTraceAndTunnelStatus();
            }
        }

        private async void RefreshTraceAndTunnelStatus()
        {
            List<string> active = NetworkEngine.GetActiveLagFreeTunnels(_configsDir);
            _perAppOn = PerAppTunnel.IsRunning;
            _tunnelOn = _perAppOn || active.Count > 0;
            _activeTunnelName = active.Count > 0 ? active[0] : (_perAppOn ? "SOMENTE NO JOGO" : "");
            UpdateTunnelVisuals();

            TraceInfo tr = await NetworkEngine.GetCloudflareTraceAsync();
            if (IsDisposed) return;

            if (_perAppOn)
            {
                TraceInfo trGame = await NetworkEngine.GetCloudflareTraceViaSocks5Async(PerAppTunnel.ProbePort);
                PerAppConnectionSummary cs = PerAppTunnel.GetConnectionSummary();
                if (IsDisposed) return;

                string winTxt = tr.Ok ? (tr.WarpOn ? "WARP" : "DIRETO") : "?";
                string gameTxt = trGame.Ok ? (trGame.WarpOn ? ("WARP " + trGame.Colo) : "DIRETO") : "pronto";
                _lblExitIp.Text = string.Format("Win: {0} • Jogo: {1} (J:{2} | W:{3})", winTxt, gameTxt, cs.GameWarpCount, cs.WindowsDirectCount);
                _lblEndpoint.Text = "Jogo: " + SmartRouter.FormatServerDisplay(PerAppTunnel.ActiveEndpoint);
            }
            else if (tr.Ok)
            {
                string warpTxt = tr.WarpOn ? "warp=on" : "warp=off";
                _lblExitIp.Text = string.Format("IP: {0} • PoP: {1} • {2}", tr.Ip, tr.Colo, warpTxt);
            }
        }

        private void UpdateTunnelVisuals()
        {
            _chart.IsTunnelActive = _tunnelOn;
            _chart.Invalidate();

            if (_perAppOn)
            {
                _btnToggleTunnel.Text = "DESATIVAR OTIMIZAÇÃO";
                _btnToggleTunnel.FillColor = Theme.AccentGreenDark;
                _btnToggleTunnel.HoverColor = Theme.AccentGreen;
                _btnToggleTunnel.BorderColor = Theme.AccentGreen;
                _btnToggleTunnel.TextColor = Color.FromArgb(10, 14, 18);

                _lblTunnelMeta.Text = "SÓ NO JOGO ATIVO  •  " + PerAppTunnel.ActiveGameProcess + "  •  Windows: DIRETO";
                _lblTunnelMeta.ForeColor = Theme.AccentGreen;

                _lblStatusPill.Text = "JOGO";
                _lblStatusPill.ForeColor = Theme.AccentGreen;
                _lblStatusPill.BackColor = Color.FromArgb(40, 0, 229, 160);
            }
            else if (_tunnelOn)
            {
                _btnToggleTunnel.Text = "DESATIVAR OTIMIZAÇÃO";
                _btnToggleTunnel.FillColor = Theme.AccentGreenDark;
                _btnToggleTunnel.HoverColor = Theme.AccentGreen;
                _btnToggleTunnel.BorderColor = Theme.AccentGreen;
                _btnToggleTunnel.TextColor = Color.FromArgb(10, 14, 18);

                _lblTunnelMeta.Text = "OTIMIZAÇÃO ATIVA  •  " + _activeTunnelName;
                _lblTunnelMeta.ForeColor = Theme.AccentGreen;

                _lblStatusPill.Text = "ON";
                _lblStatusPill.ForeColor = Theme.AccentGreen;
                _lblStatusPill.BackColor = Color.FromArgb(40, 0, 229, 160);
            }
            else
            {
                _btnToggleTunnel.Text = "ATIVAR OTIMIZAÇÃO";
                _btnToggleTunnel.FillColor = Theme.AccentRed;
                _btnToggleTunnel.HoverColor = Color.FromArgb(255, 76, 102);
                _btnToggleTunnel.BorderColor = Theme.AccentRed;
                _btnToggleTunnel.TextColor = Theme.TextPrimary;

                _lblTunnelMeta.Text = "TÚNEL DESATIVADO  •  CONEXÃO DIRETA PELO PROVEDOR";
                _lblTunnelMeta.ForeColor = Theme.TextSecondary;

                _lblStatusPill.Text = "OFF";
                _lblStatusPill.ForeColor = Theme.AccentRed;
                _lblStatusPill.BackColor = Color.FromArgb(40, 255, 46, 76);
            }
        }

        private async void PingTimer_Tick(object sender, EventArgs e)
        {
            if (_isProbing || _selectedGame == null) return;
            _isProbing = true;
            try
            {
                RegionTarget rg = Catalog.FindRegion(_selectedGame.RegionId);
                double ms;
                if (_perAppOn && PerAppTunnel.ProbePort > 0)
                {
                    ms = await NetworkEngine.MeasureSocks5HttpRttAsync("127.0.0.1", PerAppTunnel.ProbePort, "dynamodb." + rg.Id + ".amazonaws.com", 80, 2500);
                }
                else
                {
                    ms = await NetworkEngine.MeasureTcpRttAsync(rg.ProbeHost, rg.ProbePort, 1400);
                }
                if (IsDisposed) return;

                _chart.AddSample(new PingSample(ms, ms >= 0));
                double last, avg, min, max, jit, loss;
                _chart.ComputeStats(out last, out avg, out min, out max, out jit, out loss);

                if (last >= 0)
                {
                    _cardPing.ValueText = string.Format("{0:0.0} ms", last);
                    _cardPing.ValueColor = _tunnelOn ? Theme.AccentGreen : Theme.TextPrimary;
                    if (_perAppOn)
                        _cardPing.SubText = PerAppTunnel.ActiveEndpoint == "DIRECT" ? "Só no jogo (Direto ISP)" : "Só no jogo (WARP)";
                    else
                        _cardPing.SubText = _tunnelOn ? "Via túnel WireGuard" : "Rota direta ISP";
                }
                else
                {
                    _cardPing.ValueText = "TIMEOUT";
                    _cardPing.ValueColor = Theme.AccentRed;
                    _cardPing.SubText = "Sem resposta TCP";
                }

                _cardJitter.ValueText = string.Format("{0:0.0} ms", jit);
                _cardJitter.ValueColor = jit <= 5 ? Theme.AccentGreen : (jit <= 15 ? Theme.AccentAmber : Theme.AccentRed);

                if (min >= 0)
                    _cardStats.ValueText = string.Format("{0:0}/{1:0}/{2:0}", min, avg, max);
                else
                    _cardStats.ValueText = "--";

                _cardLoss.ValueText = string.Format("{0:0.0}%", loss);
                _cardLoss.ValueColor = loss == 0 ? Theme.AccentGreen : Theme.AccentRed;

                RunningGameNetInfo ni = NetworkEngine.GetRunningGameNetworkInfo(_selectedGame.ProcessName);
                UpdateSelectedGameProcLabel(ni);

                if (_overlay != null && _overlay.Visible)
                {
                    string matchInfo = "";
                    if (_lastDetectedServer != null && _lastDetectedServer.Endpoint != null)
                    {
                        matchInfo = _lastDetectedServer.IsMatchTraffic
                            ? (_lastDetectedServer.Endpoint.Ip + " " + _lastDetectedServer.Endpoint.Protocol)
                            : "LOBBY";
                    }
                    _overlay.UpdateTelemetry(_selectedGame.Name, rg.ShortName, _tunnelOn, ni.IsRunning, last, jit, loss, matchInfo);
                }
            }
            finally
            {
                _isProbing = false;
            }
        }

        private GameEntry FindRunningAutoGame()
        {
            for (int i = 0; i < _config.Games.Count; i++)
            {
                GameEntry g = _config.Games[i];
                if (!g.AutoActivate) continue;
                string cleanProc = (g.ProcessName ?? "").Trim();
                if (cleanProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    cleanProc = cleanProc.Substring(0, cleanProc.Length - 4);
                if (!string.IsNullOrEmpty(cleanProc) && _runningProcs.Contains(cleanProc))
                    return g;
            }
            return null;
        }

        private GameEntry FindAnyRunningConfiguredGame()
        {
            if (_selectedGame != null)
            {
                string cp = (_selectedGame.ProcessName ?? "").Trim();
                if (cp.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    cp = cp.Substring(0, cp.Length - 4);
                if (!string.IsNullOrEmpty(cp) && _runningProcs.Contains(cp))
                    return _selectedGame;
            }
            for (int i = 0; i < _config.Games.Count; i++)
            {
                GameEntry g = _config.Games[i];
                string cleanProc = (g.ProcessName ?? "").Trim();
                if (cleanProc.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    cleanProc = cleanProc.Substring(0, cleanProc.Length - 4);
                if (!string.IsNullOrEmpty(cleanProc) && _runningProcs.Contains(cleanProc))
                    return g;
            }
            return null;
        }

        private void ApplyDetectedRegionToUI(GameEntry game, string regionId)
        {
            if (game == null || string.IsNullOrEmpty(regionId)) return;
            if (string.Equals(game.RegionId, regionId, StringComparison.OrdinalIgnoreCase)) return;

            game.RegionId = regionId;
            ConfigStore.Save(_baseDir, _config);

            if (_selectedGame != null && string.Equals(_selectedGame.Id, game.Id, StringComparison.OrdinalIgnoreCase))
            {
                _suppressSelectionEvents = true;
                for (int i = 0; i < _regions.Count; i++)
                {
                    if (string.Equals(_regions[i].Id, regionId, StringComparison.OrdinalIgnoreCase))
                    {
                        _cmbRegion.SelectedIndex = i;
                        break;
                    }
                }
                _suppressSelectionEvents = false;
                NetworkEngine.ResetSocks5ProbeSession();
                _chart.BaselineOffMs = -1;
                _chart.ClearSamples();
                UpdateSelectedGameEndpointLabel();
            }
        }

        private async void ResolveGeoAsync(string ip)
        {
            if (_isResolvingGeo || _matchDetector == null || string.IsNullOrEmpty(ip)) return;
            _isResolvingGeo = true;
            try
            {
                ServerGeoInfo geo = await _matchDetector.ResolveServerGeoAsync(ip);
                if (IsDisposed) return;
                if (_lastDetectedServer != null && _lastDetectedServer.Endpoint != null
                    && string.Equals(_lastDetectedServer.Endpoint.Ip, ip, StringComparison.OrdinalIgnoreCase))
                {
                    _lastDetectedServer.Geo = geo;
                    UpdateSelectedGameProcLabel();
                }
            }
            catch { }
            finally
            {
                _isResolvingGeo = false;
            }
        }

        private async void MonitorTimer_Tick(object sender, EventArgs e)
        {
            // Se usuario acabou de instalar o WireGuard, atualizar banner na hora
            if (NetworkEngine.IsWireGuardInstalled() != _lastWgInstalled)
            {
                RefreshBanner();
                if (NetworkEngine.IsWireGuardInstalled())
                    Log("WireGuard oficial detectado! Pronto para ativar rotas.");
            }

            _runningProcs = NetworkEngine.GetRunningProcessNames();
            _lstGames.Invalidate();

            // 1) Deteccao automatica do servidor da partida
            GameEntry runningAnyGame = FindAnyRunningConfiguredGame();
            if (runningAnyGame != null && _matchDetector != null)
            {
                bool enableEtw = NetworkEngine.IsAdministrator() && _config.AutoMatchRouting;
                _matchDetector.UpdateTrackedGame(runningAnyGame.ProcessName, enableEtw);
                DetectedMatchServer det = _matchDetector.SampleBestEndpoint(runningAnyGame.ProcessName);
                _lastDetectedServer = det;

                if (det != null && det.Endpoint != null && det.Geo == null)
                {
                    ResolveGeoAsync(det.Endpoint.Ip);
                }
                UpdateSelectedGameProcLabel();

                // Roteamento inteligente automatico baseado no servidor da partida
                bool usePerApp = _config.PerAppRoutingOnly && PerAppTunnel.IsAvailable(_baseDir);
                bool engineReady = usePerApp ? NetworkEngine.IsAdministrator() : (NetworkEngine.IsWireGuardInstalled() && NetworkEngine.IsAdministrator());
                if (_config.AutoMatchRouting && engineReady && !_isBusy && !_isCalibrating)
                {
                    if (det != null && det.Geo != null && det.Geo.Ok && !string.Equals(_manualOffForGameId, runningAnyGame.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        string regId = det.Geo.MappedRegionId;
                        if (string.Equals(_pendingRegionId, regId, StringComparison.OrdinalIgnoreCase))
                        {
                            _pendingRegionTicks++;
                        }
                        else
                        {
                            _pendingRegionId = regId;
                            _pendingRegionTicks = 1;
                        }

                        bool confirmed = det.IsMatchTraffic ? (_pendingRegionTicks >= 2) : (_pendingRegionTicks >= 3);
                        bool cooldownReady = (DateTime.Now - _lastAutoSwitchAt).TotalSeconds >= 30.0;

                        if (confirmed && cooldownReady)
                        {
                            _isBusy = true;
                            try
                            {
                                ApplyDetectedRegionToUI(runningAnyGame, regId);
                                bool wgGlobalOn = NetworkEngine.GetActiveLagFreeTunnels(_configsDir).Count > 0;
                                RegionRouteBenchmark decision = await SmartRouter.DecideBestConnectionAsync(_baseDir, regId, wgGlobalOn, null);
                                if (IsDisposed) return;

                                if (usePerApp)
                                {
                                    string targetEp = (decision.UseTunnel && !string.IsNullOrEmpty(decision.BestEndpoint)) ? decision.BestEndpoint : "DIRECT";
                                    if (PerAppTunnel.IsRunning && string.Equals(PerAppTunnel.ActiveGameId, runningAnyGame.Id, StringComparison.OrdinalIgnoreCase))
                                    {
                                        if (string.Equals(PerAppTunnel.ActiveEndpoint, targetEp, StringComparison.OrdinalIgnoreCase))
                                        {
                                            _lastAutoDecisionSummary = "Ótimo (" + targetEp + ")";
                                            _lastAutoSwitchAt = DateTime.Now;
                                        }
                                        else
                                        {
                                            bool switched = await PerAppTunnel.SwitchEndpointAsync(targetEp);
                                            _lastAutoSwitchAt = DateTime.Now;
                                            if (switched)
                                            {
                                                string dispEp = SmartRouter.FormatServerDisplay(targetEp);
                                                Log(string.Format("AUTO-ROTA [SÓ NO JOGO | 0ms] {0} ({1}) → {2} ({3})",
                                                    runningAnyGame.Name, det.Geo.RegionShortName, dispEp, decision.Reason));
                                                _lblDiagResult.ForeColor = targetEp == "DIRECT" ? Theme.AccentCyan : Theme.AccentGreen;
                                                _lblDiagResult.Text = string.Format("Só no Jogo: {0} → {1}", det.Geo.RegionShortName, targetEp == "DIRECT" ? "DIRETO" : dispEp);
                                                RefreshTraceAndTunnelStatus();
                                                return;
                                            }
                                        }
                                    }
                                    else if (decision.UseTunnel && !string.IsNullOrEmpty(decision.BestEndpoint))
                                    {
                                        string dispEp = SmartRouter.FormatServerDisplay(decision.BestEndpoint);
                                        await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);
                                        await PerAppTunnel.StartAsync(_baseDir, runningAnyGame, decision.BestEndpoint, true);
                                        _autoActivatedForGameId = runningAnyGame.Id;
                                        _lastAutoSwitchAt = DateTime.Now;
                                        Log(string.Format("AUTO-ROTA [SÓ NO JOGO] {0} ({1}) → {2} ({3}). Windows/Chrome/Discord diretos!",
                                            runningAnyGame.Name, det.Geo.RegionShortName, dispEp, decision.Reason));
                                        _lblDiagResult.ForeColor = Theme.AccentGreen;
                                        _lblDiagResult.Text = string.Format("Só no Jogo: {0} → {1}", det.Geo.RegionShortName, dispEp);
                                        RefreshTraceAndTunnelStatus();
                                        return;
                                    }
                                    else
                                    {
                                        _lastAutoSwitchAt = DateTime.Now;
                                        _lblDiagResult.ForeColor = Theme.AccentCyan;
                                        _lblDiagResult.Text = string.Format("Só no Jogo: {0} → Direto ISP", det.Geo.RegionShortName);
                                    }
                                }
                                else if (decision.UseTunnel && !string.IsNullOrEmpty(decision.BestEndpoint))
                                {
                                    string curEp = _tunnelOn ? NetworkEngine.GetActiveTunnelEndpoint(_configsDir, _activeTunnelName) : "";
                                    if (_tunnelOn && string.Equals(curEp, decision.BestEndpoint, StringComparison.OrdinalIgnoreCase))
                                    {
                                        _lastAutoDecisionSummary = "Ótimo (" + curEp + ")";
                                        _lastAutoSwitchAt = DateTime.Now;
                                    }
                                    else
                                    {
                                        string matchIp = det.Endpoint != null ? det.Endpoint.Ip : null;
                                        string autoConf = SmartRouter.WriteAutoMatchConf(_baseDir, decision.BestEndpoint, matchIp, regId, _config.AutoMatchSplitOnly);
                                        string modeTag = _config.AutoMatchSplitOnly ? "SPLIT" : "FULL";
                                        Log(string.Format("AUTO-ROTA [{0} | {1}] → Servidor {2} ({3}). Conectando melhor túnel: {4} ({5})...",
                                            runningAnyGame.Name,
                                            modeTag,
                                            det.Endpoint != null ? det.Endpoint.Ip : regId,
                                            det.Geo.RegionShortName,
                                            decision.BestEndpoint,
                                            decision.Reason));
                                        await NetworkEngine.ActivateTunnelAsync(_configsDir, autoConf, true);
                                        _autoActivatedForGameId = runningAnyGame.Id;
                                        _lastAutoSwitchAt = DateTime.Now;
                                        _lblDiagResult.ForeColor = Theme.AccentGreen;
                                        _lblDiagResult.Text = string.Format("Auto [{0}]: {1} → {2}", modeTag, det.Geo.RegionShortName, decision.BestEndpoint);
                                        RefreshTraceAndTunnelStatus();
                                        return;
                                    }
                                }
                                else
                                {
                                    if (_tunnelOn && !string.IsNullOrEmpty(_autoActivatedForGameId))
                                    {
                                        Log(string.Format("AUTO-ROTA [{0}] → Servidor em {1}. Rota direta ISP é melhor ({2}). Desativando túnel...",
                                            runningAnyGame.Name, det.Geo.RegionShortName, decision.Reason));
                                        await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);
                                        _autoActivatedForGameId = "";
                                        _lastAutoSwitchAt = DateTime.Now;
                                        _lblDiagResult.ForeColor = Theme.AccentCyan;
                                        _lblDiagResult.Text = string.Format("Auto-Rota: {0} → Direto ISP", det.Geo.RegionShortName);
                                        RefreshTraceAndTunnelStatus();
                                        return;
                                    }
                                    else
                                    {
                                        _lastAutoSwitchAt = DateTime.Now;
                                        _lblDiagResult.ForeColor = Theme.AccentCyan;
                                        _lblDiagResult.Text = string.Format("Auto-Rota: {0} → Direto ISP (melhor)", det.Geo.RegionShortName);
                                    }
                                }
                            }
                            catch (Exception ex)
                            {
                                _lastAutoSwitchAt = DateTime.Now;
                                Log("AUTO-ROTA ERRO: " + ex.Message);
                            }
                            finally
                            {
                                _isBusy = false;
                            }
                        }
                    }
                }
            }
            else if (_matchDetector != null)
            {
                _matchDetector.StopSniffer();
                _lastDetectedServer = null;
                _pendingRegionId = "";
                _pendingRegionTicks = 0;
            }

            if (!_config.GlobalAutoMonitor || _isBusy || _isCalibrating) return;
            bool autoPerApp = _config.PerAppRoutingOnly && PerAppTunnel.IsAvailable(_baseDir);
            if (!NetworkEngine.IsAdministrator() || (!autoPerApp && !NetworkEngine.IsWireGuardInstalled())) return;

            GameEntry runningAutoGame = FindRunningAutoGame();
            if (runningAutoGame == null)
            {
                _manualOffForGameId = "";
            }

            if (runningAutoGame != null && !_tunnelOn)
            {
                // Se Auto-Rota estiver ativo e ja detectou um servidor de partida com GeoIP, deixa a Auto-Rota decidir
                if (_config.AutoMatchRouting && _lastDetectedServer != null && _lastDetectedServer.Geo != null && _lastDetectedServer.Geo.Ok)
                    return;
                if (string.Equals(_manualOffForGameId, runningAutoGame.Id, StringComparison.OrdinalIgnoreCase))
                    return;
                if (DateTime.Now < _autoCooldownUntil) return;
                _isBusy = true;
                try
                {
                    string confPath = Path.Combine(_configsDir, runningAutoGame.RouteFile);
                    if (autoPerApp)
                    {
                        string ep = NetworkEngine.ReadEndpointFromConf(confPath);
                        if (string.IsNullOrEmpty(ep) || ep == "-") ep = "188.114.96.1:2408";
                        Log("AUTO [SÓ NO JOGO]: '" + runningAutoGame.Name + "' detectado! Isolando rota em " + runningAutoGame.ProcessName + ".exe (" + ep + ")...");
                        await PerAppTunnel.StartAsync(_baseDir, runningAutoGame, ep, true);
                    }
                    else
                    {
                        Log("AUTO: '" + runningAutoGame.Name + "' detectado! Ativando túnel...");
                        await NetworkEngine.ActivateTunnelAsync(_configsDir, confPath);
                    }
                    _autoActivatedForGameId = runningAutoGame.Id;
                    _autoCooldownUntil = DateTime.MinValue;
                    RefreshTraceAndTunnelStatus();
                }
                catch (Exception ex)
                {
                    _autoCooldownUntil = DateTime.Now.AddSeconds(45);
                    Log("AUTO ERRO (nova tentativa em 45s): " + ex.Message);
                }
                finally
                {
                    _isBusy = false;
                }
            }
            else if (runningAutoGame == null && _tunnelOn && !string.IsNullOrEmpty(_autoActivatedForGameId))
            {
                _isBusy = true;
                try
                {
                    Log("AUTO: Jogo fechado! Desativando túnel e restaurando internet direta...");
                    if (PerAppTunnel.IsRunning) PerAppTunnel.Stop();
                    await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);
                    _autoActivatedForGameId = "";
                    RefreshTraceAndTunnelStatus();
                }
                catch (Exception ex)
                {
                    Log("AUTO ERRO ao desativar: " + ex.Message);
                }
                finally
                {
                    _isBusy = false;
                }
            }
        }

        private async void BtnBench_Click(object sender, EventArgs e)
        {
            if (_isBusy || _selectedGame == null) return;
            _isBusy = true;
            _btnBench.Enabled = false;
            _btnOptimize.Enabled = false;
            _lblDiagResult.ForeColor = Theme.AccentAmber;
            _lblDiagResult.Text = "Testando OFF vs ON...";

            try
            {
                RegionTarget rg = Catalog.FindRegion(_selectedGame.RegionId);
                string confPath = Path.Combine(_configsDir, _selectedGame.RouteFile);
                OffVsOnResult res = await NetworkEngine.RunOffVsOnBenchmarkAsync(_baseDir, confPath, rg, 6, delegate(string msg)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new Action(delegate { Log(msg); })); } catch { }
                    }
                });

                if (IsDisposed) return;
                if (!string.IsNullOrEmpty(res.Error))
                {
                    _lblDiagResult.ForeColor = Theme.AccentRed;
                    _lblDiagResult.Text = res.Error;
                    Log("BENCHMARK: " + res.Error);
                    return;
                }

                _chart.BaselineOffMs = res.OffAvgMs;
                _chart.Invalidate();

                string deltaStr = res.DeltaMs < 0
                    ? string.Format("{0:0.0} ms (MELHOR)", res.DeltaMs)
                    : string.Format("+{0:0.0} ms", res.DeltaMs);
                _lblDiagResult.ForeColor = res.DeltaMs < 0 ? Theme.AccentGreen : Theme.AccentAmber;
                _lblDiagResult.Text = string.Format("OFF: {0:0.0}ms → ON: {1:0.0}ms | {2}", res.OffAvgMs, res.OnAvgMs, deltaStr);

                Log(string.Format("RESULTADO [{0}] ({1}, warp={2}): OFF={3:0.0}ms (jit {4:0.0}) | ON={5:0.0}ms (jit {6:0.0}) | {7}",
                    res.RegionName, res.Endpoint, res.WarpVerified ? "on" : "?", res.OffAvgMs, res.OffJitterMs, res.OnAvgMs, res.OnJitterMs, deltaStr));
            }
            finally
            {
                _isBusy = false;
                _btnBench.Enabled = true;
                _btnOptimize.Enabled = true;
            }
        }

        private async void BtnOptimize_Click(object sender, EventArgs e)
        {
            if (_isBusy || _selectedGame == null) return;
            if (NetworkEngine.GetActiveLagFreeTunnels(_configsDir).Count > 0)
            {
                MessageBox.Show(this, "Desative o túnel WireGuard global antes de rodar o otimizador de endpoints.", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            _isBusy = true;
            _btnBench.Enabled = false;
            _btnOptimize.Enabled = false;
            _lblDiagResult.ForeColor = Theme.AccentCyan;
            _lblDiagResult.Text = "Otimizando endpoints...";

            try
            {
                RegionTarget rg = Catalog.FindRegion(_selectedGame.RegionId);
                string confPath = Path.Combine(_configsDir, _selectedGame.RouteFile);
                List<EndpointRankItem> ranking = await NetworkEngine.OptimizeBestEndpointAsync(_baseDir, confPath, rg, delegate(string msg)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new Action(delegate { Log(msg); })); } catch { }
                    }
                });

                if (IsDisposed || ranking.Count == 0 || !ranking[0].Ok)
                {
                    _lblDiagResult.ForeColor = Theme.AccentRed;
                    _lblDiagResult.Text = "Não foi possível testar os endpoints.";
                    return;
                }

                EndpointRankItem best = ranking[0];
                string bestDisp = string.IsNullOrEmpty(best.ServerLabel) ? SmartRouter.FormatServerDisplay(best.Endpoint) : best.ServerLabel;
                System.Text.StringBuilder topSb = new System.Text.StringBuilder();
                int topN = Math.Min(3, ranking.Count);
                for (int i = 0; i < topN; i++)
                {
                    if (!ranking[i].Ok) break;
                    string lbl = string.IsNullOrEmpty(ranking[i].ServerLabel) ? SmartRouter.FormatServerDisplay(ranking[i].Endpoint) : ranking[i].ServerLabel;
                    topSb.AppendLine(string.Format("{0}. {1}  ({2:0.0} ms | jit {3:0.0} ms)", i + 1, lbl, ranking[i].AvgMs, ranking[i].JitterMs));
                }

                Log(string.Format("Melhor servidor para {0}: {1} ({2:0.0} ms, jitter {3:0.0} ms) [entre {4} testados]",
                    rg.ShortName, bestDisp, best.AvgMs, best.JitterMs, ranking.Count));

                if (SmartRouter.IsCustomServerId(best.Endpoint))
                {
                    string cMsg = string.Format("Top 3 servidores para {0}:\n\n{1}\nO servidor vencedor é customizado ({2}). A Auto-Rota já usa ele automaticamente!",
                        rg.Name, topSb.ToString(), bestDisp);
                    MessageBox.Show(this, cMsg, "Otimizador de Rota — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    _lblDiagResult.ForeColor = Theme.AccentGreen;
                    _lblDiagResult.Text = "Melhor: " + bestDisp + " (" + best.AvgMs.ToString("0.0") + " ms)";
                    return;
                }

                string summary = string.Format("Top 3 servidores para {0}:\n\n{1}\nDeseja atualizar '{2}' para {3}?",
                    rg.Name, topSb.ToString(), _selectedGame.RouteFile, best.Endpoint);

                if (MessageBox.Show(this, summary, "Otimizador de Rota — LAGFREE", MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
                {
                    if (NetworkEngine.UpdateEndpointInConf(confPath, best.Endpoint))
                    {
                        UpdateSelectedGameEndpointLabel();
                        Log("Endpoint atualizado em " + _selectedGame.RouteFile + " -> " + best.Endpoint);
                        _lblDiagResult.ForeColor = Theme.AccentGreen;
                        _lblDiagResult.Text = "Rota atualizada: " + best.Endpoint;
                    }
                }
                else
                {
                    _lblDiagResult.Text = "Melhor: " + best.Endpoint + " (" + best.AvgMs.ToString("0.0") + " ms)";
                }
            }
            finally
            {
                _isBusy = false;
                _btnBench.Enabled = true;
                _btnOptimize.Enabled = true;
            }
        }

        private string FormatServersButtonText()
        {
            int warpCnt;
            int customCnt;
            int total = SmartRouter.GetTotalServerCount(_baseDir, out warpCnt, out customCnt);
            return "Servidores (" + total + ")";
        }

        private void BtnServers_Click(object sender, EventArgs e)
        {
            using (ServersDialog dlg = new ServersDialog(_baseDir))
            {
                dlg.ShowDialog(this);
                if (dlg.ServersChanged)
                {
                    if (_btnServers != null) _btnServers.Text = FormatServersButtonText();
                    IpFilterAndCidrHelper.LoadCustomServerIps(_baseDir);
                    int warpCnt;
                    int customCnt;
                    int total = SmartRouter.GetTotalServerCount(_baseDir, out warpCnt, out customCnt);
                    Log(string.Format("Lista de servidores atualizada: {0} total ({1} WARP + {2} customizados). Clique em 'Calibrar Auto' para medir.",
                        total, warpCnt, customCnt));
                    if (_perAppOn)
                    {
                        Log("Aviso: desative e reative o túnel 'Somente no Jogo' para incluir os novos servidores no hot-switch.");
                    }
                }
            }
        }

        private void BtnCalibrate_Click(object sender, EventArgs e)
        {
            if (_isBusy || _isCalibrating) return;
            if (NetworkEngine.GetActiveLagFreeTunnels(_configsDir).Count > 0)
            {
                MessageBox.Show(this, "Desative o túnel WireGuard global antes de calibrar as rotas automáticas.", "LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            RunBackgroundCalibrationAsync(true);
        }

        private async void RunBackgroundCalibrationAsync(bool userInitiated)
        {
            if (_isCalibrating || _isBusy || NetworkEngine.GetActiveLagFreeTunnels(_configsDir).Count > 0) return;
            _isCalibrating = true;
            if (_btnBench != null) _btnBench.Enabled = false;
            if (_btnOptimize != null) _btnOptimize.Enabled = false;
            if (_btnCalibrate != null) _btnCalibrate.Enabled = false;
            if (_btnServers != null) _btnServers.Enabled = false;
            _lblDiagResult.ForeColor = Theme.AccentCyan;
            _lblDiagResult.Text = "Calibrando rotas...";

            try
            {
                int warpCnt;
                int customCnt;
                int totalSrv = SmartRouter.GetTotalServerCount(_baseDir, out warpCnt, out customCnt);
                Log(userInitiated
                    ? string.Format("Calibrando automaticamente {0} regiões contra {1} servidores ({2} WARP + {3} custom)...", _regions.Count, totalSrv, warpCnt, customCnt)
                    : string.Format("Auto-calibração inicial ({0} regiões x {1} servidores, em background)...", _regions.Count, totalSrv));

                List<RegionRouteBenchmark> results = await SmartRouter.CalibrateAllRegionsAsync(_baseDir, delegate(string msg)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new Action(delegate { Log(msg); })); } catch { }
                    }
                });

                if (IsDisposed) return;
                if (results.Count == 0)
                {
                    _lblDiagResult.ForeColor = Theme.AccentAmber;
                    _lblDiagResult.Text = "Falha na calibração.";
                    Log("CALIBRAÇÃO: não foi possível obter medições.");
                    return;
                }

                for (int i = 0; i < results.Count; i++)
                {
                    RegionRouteBenchmark r = results[i];
                    string rec = r.UseTunnel ? SmartRouter.FormatServerDisplay(r.BestEndpoint) : "DIRETO ISP";
                    Log(string.Format("  [{0}] Direto={1:0.0}ms | Melhor={2:0.0}ms ({3}) → {4} ({5})",
                        r.ShortName, r.DirectAvgMs, r.BestWarpAvgMs, SmartRouter.FormatServerDisplay(r.BestEndpoint), rec, r.Reason));
                }

                _lblDiagResult.ForeColor = Theme.AccentGreen;
                _lblDiagResult.Text = string.Format("Calibrado ({0} reg / {1} srv)", results.Count, totalSrv);
            }
            catch (Exception ex)
            {
                if (!IsDisposed)
                {
                    _lblDiagResult.ForeColor = Theme.AccentRed;
                    _lblDiagResult.Text = "Erro na calibração.";
                    Log("CALIBRAÇÃO ERRO: " + ex.Message);
                }
            }
            finally
            {
                _isCalibrating = false;
                if (!IsDisposed)
                {
                    if (_btnBench != null) _btnBench.Enabled = true;
                    if (_btnOptimize != null) _btnOptimize.Enabled = true;
                    if (_btnCalibrate != null) _btnCalibrate.Enabled = true;
                    if (_btnServers != null) _btnServers.Enabled = true;
                }
            }
        }

        private void HideToTray()
        {
            Hide();
            _trayIcon.ShowBalloonTip(1500, "LAGFREE", "Continua monitorando em segundo plano. Duplo clique no ícone para abrir.", ToolTipIcon.Info);
        }

        private void RestoreFromTray()
        {
            Show();
            WindowState = FormWindowState.Normal;
            Activate();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && _config.MinimizeToTray && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                HideToTray();
                return;
            }

            if (_pingTimer != null) _pingTimer.Stop();
            if (_monitorTimer != null) _monitorTimer.Stop();
            if (_traceTimer != null) _traceTimer.Stop();
            if (_matchDetector != null) { _matchDetector.Dispose(); _matchDetector = null; }
            if (_overlay != null) { _overlay.Close(); _overlay.Dispose(); }
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }

            if (PerAppTunnel.IsRunning)
            {
                try { PerAppTunnel.Stop(); } catch { }
            }
            if (_tunnelOn && !string.IsNullOrEmpty(_autoActivatedForGameId))
            {
                try { NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir).Wait(4000); } catch { }
            }

            base.OnFormClosing(e);
        }

        private void DarkCombo_DrawItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            ComboBox cb = (ComboBox)sender;
            bool sel = (e.State & DrawItemState.Selected) == DrawItemState.Selected;
            Color bg = sel ? Color.FromArgb(42, 50, 72) : Theme.BgInput;
            using (SolidBrush br = new SolidBrush(bg))
            {
                e.Graphics.FillRectangle(br, e.Bounds);
            }
            string txt = cb.Items[e.Index].ToString();
            using (Font f = new Font("Segoe UI", 8.6f))
            {
                TextRenderer.DrawText(e.Graphics, txt, f, e.Bounds, Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }

        private async void CheckForUpdatesAsync(bool userInitiated)
        {
            if (_isCheckingUpdate || IsDisposed) return;
            _isCheckingUpdate = true;
            if (userInitiated && _btnUpdate != null)
            {
                _btnUpdate.Enabled = false;
                _btnUpdate.Text = "Verificando no GitHub...";
            }
            try
            {
                UpdateCheckResult res = await AutoUpdater.CheckForUpdateAsync();
                if (IsDisposed) return;
                if (!res.Ok)
                {
                    if (userInitiated)
                    {
                        Log("OTA: " + res.Error);
                        MessageBox.Show(this, res.Error, "Atualização OTA — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    return;
                }

                _latestUpdate = res;
                if (res.UpdateAvailable)
                {
                    if (_btnUpdate != null)
                    {
                        _btnUpdate.IsOutlined = false;
                        _btnUpdate.FillColor = Theme.AccentGreenDark;
                        _btnUpdate.HoverColor = Theme.AccentGreen;
                        _btnUpdate.BorderColor = Theme.AccentGreen;
                        _btnUpdate.TextColor = Color.FromArgb(10, 14, 18);
                        _btnUpdate.Text = "Atualizar OTA → v" + res.LatestVersion;
                        _btnUpdate.Invalidate();
                    }
                    Log(string.Format("NOVA VERSÃO DISPONÍVEL: v{0} (atual v{1}). Clique em 'Atualizar OTA' na barra lateral!", res.LatestVersion, AppMeta.Version));
                }
                else
                {
                    if (_btnUpdate != null)
                    {
                        _btnUpdate.Text = "v" + AppMeta.Version + "  •  Atualizado (OTA)";
                    }
                    if (userInitiated)
                    {
                        string msg = string.Format("Você já está usando a versão mais recente (v{0}).", AppMeta.Version);
                        Log("OTA: " + msg);
                        MessageBox.Show(this, msg, "Atualização OTA — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    }
                }
            }
            catch (Exception ex)
            {
                if (userInitiated)
                    Log("OTA ERRO: " + ex.Message);
            }
            finally
            {
                _isCheckingUpdate = false;
                if (!IsDisposed && _btnUpdate != null)
                {
                    _btnUpdate.Enabled = true;
                    if (_latestUpdate == null || !_latestUpdate.UpdateAvailable)
                    {
                        if (string.IsNullOrEmpty(_btnUpdate.Text) || _btnUpdate.Text.StartsWith("Verificando"))
                            _btnUpdate.Text = "v" + AppMeta.Version + "  •  Verificar Update (OTA)";
                    }
                }
            }
        }

        private async void BtnUpdate_Click(object sender, EventArgs e)
        {
            if (_isCheckingUpdate) return;
            if (_latestUpdate == null || !_latestUpdate.UpdateAvailable)
            {
                CheckForUpdatesAsync(true);
                return;
            }

            string notes = (_latestUpdate.ReleaseNotes ?? "").Trim();
            if (notes.Length > 500) notes = notes.Substring(0, 500) + "...";
            string prompt = string.Format("Nova versão disponível: v{0} (atual: v{1})\n\n{2}\n\nDeseja baixar, verificar SHA-256 e atualizar agora?",
                _latestUpdate.LatestVersion, AppMeta.Version, string.IsNullOrEmpty(notes) ? "Melhorias e correções gerais." : notes);

            if (MessageBox.Show(this, prompt, "Atualização OTA — LAGFREE", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes)
                return;

            _btnUpdate.Enabled = false;
            _btnUpdate.Text = "Baixando OTA...";
            try
            {
                if (PerAppTunnel.IsRunning) PerAppTunnel.Stop();
                await NetworkEngine.DeactivateAllLagFreeTunnelsAsync(_configsDir);

                string mode = await AutoUpdater.ApplyUpdateAndRestartAsync(_latestUpdate, delegate(string msg)
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new Action(delegate { Log("OTA: " + msg); })); } catch { }
                    }
                });
                Log("OTA aplicado (" + mode + "). Reiniciando...");
                _forceExit = true;
                Close();
            }
            catch (Exception ex)
            {
                Log("OTA FALHA: " + ex.Message);
                MessageBox.Show(this, "Não foi possível aplicar a atualização:\n\n" + ex.Message, "Atualização OTA — LAGFREE", MessageBoxButtons.OK, MessageBoxIcon.Error);
                if (!IsDisposed && _btnUpdate != null)
                {
                    _btnUpdate.Enabled = true;
                    _btnUpdate.Text = "Atualizar OTA → v" + _latestUpdate.LatestVersion;
                }
            }
        }

        private void Log(string message)
        {
            if (IsDisposed || _txtLog == null) return;
            string line = string.Format("[{0}] {1}{2}", DateTime.Now.ToString("HH:mm:ss"), message, Environment.NewLine);
            _txtLog.AppendText(line);
        }
    }
}
