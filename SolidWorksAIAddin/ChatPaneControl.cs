using System;
using Environment = System.Environment; // alias: SolidWorks.Interop.sldworks also has an "Environment" type (CS0104)
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SolidWorks.Interop.sldworks;

namespace SolidWorksAIAddin
{
    /// <summary>
    /// Chat pane hosted inside SolidWorks' Task Pane (Phase 2 of the project):
    /// the user clicks the add-in's Task Pane tab, types a request here and gets
    /// the answer here - no Terminal / CMD / PowerShell involved.
    ///
    /// It talks to the model API directly and executes the model's tool calls
    /// through the same Commands class the localhost bridge uses, marshalled
    /// onto SolidWorks' main thread by MainThreadDispatcher. Two providers:
    /// Gemini (GeminiChatClient) and any OpenAI-compatible server
    /// (OpenAiChatClient - Ollama / LM Studio locally, or OpenRouter / Groq /
    /// DeepSeek in the cloud), chosen in the Provider box. Settings live only
    /// in user environment variables saved from this pane (GEMINI_API_KEY,
    /// OPENAI_API_KEY, SWAI_PROVIDER, SWAI_BASE_URL, SWAI_API_TYPE,
    /// SWAI_GEMINI_MODEL, SWAI_OPENAI_MODEL, per-preset SWAI_P_<ID>_*) - never in code or files.
    /// UI text is English on purpose (the user's standing preference for tooling).
    ///
    /// Layout: a bordered connection section, a stretching conversation,
    /// and a separate multiline composer. Native table layouts size the
    /// controls at different pane widths; Segoe UI and a restrained blue /
    /// slate palette keep the pane consistent with a CAD workspace.
    /// </summary>
    public class ChatPaneControl : UserControl
    {
        // Shared appearance; spacing uses an 8 / 12 / 16 pixel rhythm at 96 DPI.
        private static readonly Color PaneBack = Color.FromArgb(245, 247, 250);  // #F5F7FA
        private static readonly Color GroupBack = Color.FromArgb(232, 238, 244); // #E8EEF4
        private static readonly Color GroupText = Color.FromArgb(30, 41, 59);   // #1E293B
        private static readonly Color Accent = Color.FromArgb(3, 105, 161);       // #0369A1
        private static readonly Color AccentHover = Color.FromArgb(7, 89, 133);   // #075985
        private static readonly Color AccentBorder = Color.FromArgb(12, 74, 110); // #0C4A6E
        private static readonly Color BtnBack = Color.White;
        private static readonly Color BtnHover = Color.FromArgb(232, 238, 244);  // #E8EEF4
        private static readonly Color BtnBorder = Color.FromArgb(203, 213, 225); // #CBD5E1
        private static readonly Color UserBlue = Color.FromArgb(3, 105, 161);      // = Accent
        private static readonly Color MutedText = Color.FromArgb(71, 85, 105);    // #475569
        private static readonly Color Destructive = Color.FromArgb(220, 38, 38);  // #DC2626
        private static readonly Color DotReady = Color.FromArgb(22, 163, 74);     // #16A34A
        private static readonly Color DotBusy = Color.FromArgb(217, 119, 6);      // #D97706
        private static readonly Color DotIdle = Color.FromArgb(148, 163, 184);    // #94A3B8

        private static readonly Font UiFont = new Font("Segoe UI", 9f);
        private static readonly Font BoldFont = new Font("Segoe UI", 9f, FontStyle.Bold);
        private static readonly Font GroupFont = BoldFont;
        private static readonly Font TitleFont = new Font("Segoe UI", 11f, FontStyle.Bold);
        private static readonly Font ChatFont = new Font("Segoe UI", 9.5f);
        private static readonly Font ChatBoldFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private static readonly Font HintFont = new Font("Segoe UI", 8.5f);

        private ISldWorks _sw;
        private MainThreadDispatcher _dispatcher;
        private Commands _commands;
        private GeminiChatClient _geminiClient;
        private OpenAiChatClient _openAiClient;
        private string _geminiBuiltFor; // "key|model" the live Gemini client was built with
        private string _openAiBuiltFor; // "key|base|model|api" for the OpenAI client
        private bool _busy;
        private volatile bool _paneGone; // set on Dispose: in-flight sends must stop touching UI/tools
        private string _memoryTail = ""; // PaneMemory journal tail, injected into the clients
        private System.Collections.Generic.List<string> _traceCollector; // tool outcomes of the send in flight

        // Per-provider settings; the boxes always show the active provider's.
        private string _shownProvider = "gemini";
        private bool _suppressProviderEvent;
        private string _geminiKey = "", _geminiModel = "gemini-2.5-flash";
        private string _openAiKey = "", _openAiModel = "", _openAiBase = "http://localhost:11434/v1";
        private string _openAiApi = "chat"; // "chat" (Chat Completions) or "responses" (Responses API)

        // Provider presets: besides the native Gemini client, the pane
        // offers named OpenAI-compatible presets. Picking one fills its base
        // URL and a suggested model; each preset remembers its own key,
        // model, base URL and API flavour (user env vars SWAI_P_<ID>_KEY /
        // _MODEL / _URL / _API). "custom" is the free-form slot.
        private sealed class ProviderPreset
        {
            public string Id, Name, BaseUrl, Model;
        }
        private static readonly ProviderPreset[] Presets =
        {
            new ProviderPreset { Id = "gemini",    Name = "Gemini" },
            new ProviderPreset { Id = "openai",    Name = "OpenAI",             BaseUrl = "https://api.openai.com/v1",           Model = "gpt-4o" },
            new ProviderPreset { Id = "anthropic", Name = "Anthropic (Claude)", BaseUrl = "https://api.anthropic.com/v1",       Model = "claude-sonnet-4-5" },
            new ProviderPreset { Id = "nvidia",    Name = "NVIDIA",             BaseUrl = "https://integrate.api.nvidia.com/v1", Model = "nvidia/nemotron-3.5-super-vl-120b-a12b" },
            new ProviderPreset { Id = "openrouter", Name = "OpenRouter",        BaseUrl = "https://openrouter.ai/api/v1",         Model = "deepseek/deepseek-chat" },
            new ProviderPreset { Id = "deepseek",  Name = "DeepSeek",           BaseUrl = "https://api.deepseek.com/v1",          Model = "deepseek-chat" },
            new ProviderPreset { Id = "groq",      Name = "Groq",               BaseUrl = "https://api.groq.com/openai/v1",       Model = "llama-3.3-70b-versatile" },
            new ProviderPreset { Id = "together",  Name = "Together",           BaseUrl = "https://api.together.xyz/v1",          Model = "meta-llama/Llama-3.3-70B-Instruct-Turbo" },
            new ProviderPreset { Id = "mistral",   Name = "Mistral",            BaseUrl = "https://api.mistral.ai/v1",            Model = "mistral-large-latest" },
            new ProviderPreset { Id = "xai",       Name = "xAI (Grok)",         BaseUrl = "https://api.x.ai/v1",                  Model = "grok-4" },
            new ProviderPreset { Id = "ollama",    Name = "Ollama (local)",     BaseUrl = "http://localhost:11434/v1",            Model = "llama3.1" },
            new ProviderPreset { Id = "custom",    Name = "Custom",             BaseUrl = "http://localhost:11434/v1",            Model = "" },
        };
        private sealed class ProviderSlot
        {
            public string Key = "", Model = "", Base = "", Api = "";
        }
        private readonly System.Collections.Generic.Dictionary<string, ProviderSlot> _slots =
            new System.Collections.Generic.Dictionary<string, ProviderSlot>();

        private static ProviderPreset PresetById(string id)
        {
            foreach (var p in Presets)
                if (string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) return p;
            return Presets[Presets.Length - 1]; // custom
        }
        private static int IndexOfPreset(string id)
        {
            for (int i = 0; i < Presets.Length; i++)
                if (string.Equals(Presets[i].Id, id, StringComparison.OrdinalIgnoreCase)) return i;
            return 0;
        }
        private ProviderSlot SlotFor(string id)
        {
            ProviderSlot slot;
            if (!_slots.TryGetValue(id, out slot)) { slot = new ProviderSlot(); _slots[id] = slot; }
            return slot;
        }
        /// <summary>Copy the live OpenAI fields into the shown preset's slot.</summary>
        private void StashCurrentSlot()
        {
            if (_shownProvider == "gemini") return;
            var slot = SlotFor(_shownProvider);
            slot.Key = _openAiKey; slot.Model = _openAiModel;
            slot.Base = _openAiBase; slot.Api = _openAiApi;
        }
        /// <summary>Load a preset's slot into the live OpenAI fields,
        /// falling back to the preset's suggested model / base URL.</summary>
        private void LoadSlot(string id)
        {
            var preset = PresetById(id);
            var slot = SlotFor(preset.Id);
            _openAiKey = slot.Key;
            _openAiModel = slot.Model.Length > 0 ? slot.Model : (preset.Model ?? "");
            _openAiBase = slot.Base.Length > 0 ? slot.Base : (preset.BaseUrl ?? "");
            _openAiApi = slot.Api == "responses" ? "responses" : "chat";
        }

        private TableLayoutPanel _root;
        private TableLayoutPanel _connectionRows;
        private Label[] _settingsLabels;
        private Control[] _settingsEditors;
        private int _connectionLayout = -1;
        private Label _modelLabel;
        private ComboBox _providerBox;
        private TextBox _keyBox;
        private Label _baseUrlLabel;
        private ComboBox _baseUrlBox;
        private Button _keyToggle;
        private Label _apiLabel;
        private ComboBox _apiBox;
        private TextBox _modelBox;
        private Label _status;
        private Label _statusDot;
        private RichTextBox _history;
        private TextBox _input;
        private Button _sendBtn;
        private Button _planBtn;
        private Button _saveBtn;
        private Button _clearBtn;

        public ChatPaneControl()
        {
            BuildUi();
        }

        /// <summary>Called by SwAddin right after the control is created.</summary>
        public void Initialize(ISldWorks sw, MainThreadDispatcher dispatcher)
        {
            _sw = sw;
            _dispatcher = dispatcher;
            _commands = new Commands(sw);

            _geminiKey = ReadEnv("GEMINI_API_KEY") ?? "";
            _geminiModel = ReadEnv("SWAI_GEMINI_MODEL") ?? "gemini-2.5-flash";
            // Per-preset slots: each OpenAI-compatible preset remembers its
            // own key / model / base URL / API flavour.
            foreach (var p in Presets)
            {
                if (p.Id == "gemini") continue;
                var slot = SlotFor(p.Id);
                string pre = "SWAI_P_" + p.Id.ToUpperInvariant() + "_";
                slot.Key = ReadEnv(pre + "KEY") ?? "";
                slot.Model = ReadEnv(pre + "MODEL") ?? "";
                slot.Base = ReadEnv(pre + "URL") ?? "";
                slot.Api = ReadEnv(pre + "API") ?? "";
            }
            // Which provider was shown last? This version saves SWAI_PROVIDER
            // as "gemini" or "preset:<id>". The pre-preset version saved
            // "openai" for its single OpenAI-compatible slot: migrate that to
            // the preset whose URL matches the saved base URL (else Custom)
            // and seed the slot from the legacy single-slot variables.
            string savedProvider = ReadEnv("SWAI_PROVIDER") ?? "";
            string initial = "gemini";
            if (savedProvider.StartsWith("preset:", StringComparison.OrdinalIgnoreCase))
                initial = PresetById(savedProvider.Substring(7)).Id;
            else if (string.Equals(savedProvider, "openai", StringComparison.OrdinalIgnoreCase))
            {
                string legacyBase = (ReadEnv("SWAI_BASE_URL") ?? "").Trim();
                initial = "custom";
                if (legacyBase.Length > 0)
                    foreach (var p in Presets)
                        if (p.BaseUrl != null && string.Equals(p.BaseUrl, legacyBase, StringComparison.OrdinalIgnoreCase))
                            initial = p.Id;
                var slot = SlotFor(initial);
                if (slot.Key.Length == 0) slot.Key = ReadEnv("OPENAI_API_KEY") ?? "";
                if (slot.Model.Length == 0) slot.Model = ReadEnv("SWAI_OPENAI_MODEL") ?? "";
                if (slot.Base.Length == 0) slot.Base = legacyBase;
                if (slot.Api.Length == 0) slot.Api = ReadEnv("SWAI_API_TYPE") ?? "chat";
            }
            LoadSlot(initial != "gemini" ? initial : "custom");
            _providerBox.SelectedIndexChanged += OnProviderChanged;
            _suppressProviderEvent = true;
            _providerBox.SelectedIndex = IndexOfPreset(initial);
            _suppressProviderEvent = false;
            ApplyProviderToBoxes();

            AppendLine("Type a request and press Send (Enter). Example: \"Build a plate 100x80x8 mm, then report its volume.\"",
                MutedText, false);
            _memoryTail = PaneMemory.LoadTail();
            if (_memoryTail.Length > 0)
                AppendLine("Memory loaded: previous works and fixes are in my context (journal: " + PaneMemory.DisplayPath + ").",
                    MutedText, false);
            RefreshStatus();
        }

        // ---------------- UI construction (code-only, no designer file) ----------------

        private static Button FlatButton(string text, bool primary)
        {
            var b = new Button
            {
                Text = text,
                Font = UiFont,
                FlatStyle = FlatStyle.Flat,
                UseVisualStyleBackColor = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                MinimumSize = new Size(64, 32),
                Padding = new Padding(12, 4, 12, 4),
                Margin = new Padding(0),
            };
            if (primary)
            {
                b.BackColor = Accent;
                b.ForeColor = Color.White;
                b.Font = BoldFont;
                b.FlatAppearance.BorderColor = AccentBorder;
                b.FlatAppearance.MouseOverBackColor = AccentHover;
                b.FlatAppearance.MouseDownBackColor = AccentBorder;
            }
            else
            {
                b.BackColor = BtnBack;
                b.ForeColor = GroupText;
                b.FlatAppearance.BorderColor = BtnBorder;
                b.FlatAppearance.MouseOverBackColor = BtnHover;
                b.FlatAppearance.MouseDownBackColor = GroupBack;
            }
            return b;
        }

        private static Label GroupHeader(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0),
                ForeColor = GroupText,
                Font = GroupFont,
                TextAlign = ContentAlignment.MiddleLeft,
            };
        }

        private void BuildUi()
        {
            SuspendLayout();
            AutoScaleDimensions = new SizeF(96f, 96f);
            AutoScaleMode = AutoScaleMode.Dpi;
            Dock = DockStyle.Fill;
            MinimumSize = new Size(240, 0);
            Size = new Size(330, 640);
            BackColor = PaneBack;
            Font = UiFont;
            ForeColor = GroupText;

            _root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoScroll = true,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0),
                Padding = new Padding(12),
                BackColor = PaneBack,
            };
            _root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            _root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(_root);

            _root.Controls.Add(BuildTopSection(), 0, 0);
            _root.Controls.Add(BuildChatSection(), 0, 1);
            _root.Controls.Add(BuildInputSection(), 0, 2);
            _root.Controls.Add(BuildStatusSection(), 0, 3);
            ResumeLayout(true);
        }

        private Panel BuildTopSection()
        {
            var top = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0, 0, 0, 12),
                BackColor = PaneBack,
            };
            top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            top.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var title = new Label
            {
                Text = "SolidWorks AI Chat",
                AutoSize = true,
                Dock = DockStyle.Top,
                Font = TitleFont,
                ForeColor = GroupText,
                Margin = new Padding(0, 0, 0, 12),
            };
            top.Controls.Add(title, 0, 0);

            // The outer panel supplies a subtle one-pixel border. All field
            // positions inside it come from table layout, not coordinates.
            var border = new Panel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(1),
                Margin = new Padding(0),
                BackColor = BtnBorder,
            };
            var settings = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(12),
                Margin = new Padding(0),
                BackColor = Color.White,
            };
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            settings.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 12),
            };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heading.Controls.Add(GroupHeader("Connection"), 0, 0);
            _saveBtn = FlatButton("Save", false);
            _saveBtn.MinimumSize = new Size(56, 28);
            _saveBtn.Padding = new Padding(8, 2, 8, 2);
            _saveBtn.Click += OnSaveKey;
            heading.Controls.Add(_saveBtn, 1, 0);
            settings.Controls.Add(heading, 0, 0);

            _connectionRows = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 5,
                Margin = new Padding(0),
            };
            _connectionRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _connectionRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 5; i++)
                _connectionRows.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var providerLabel = SettingsLabel("Provider:");
            _providerBox = new ComboBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 0, 8),
                DropDownStyle = ComboBoxStyle.DropDownList,
                IntegralHeight = false,
                DropDownWidth = 200,
                Font = UiFont,
            };
            foreach (var p in Presets) _providerBox.Items.Add(p.Name);
            // No SelectedIndex here and no event hookup: Initialize attaches
            // the handler and picks the saved provider (avoids the handler
            // firing mid-construction, before the other boxes exist).
            var keyLabel = SettingsLabel("API Key:");
            _keyBox = new TextBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0),
                UseSystemPasswordChar = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            _baseUrlLabel = SettingsLabel("Base URL:");
            _baseUrlLabel.Visible = false;
            _baseUrlBox = new ComboBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 0, 8),
                DropDownStyle = ComboBoxStyle.DropDown, // editable: presets or a typed URL
                DropDownWidth = 320,
                Font = UiFont,
                Visible = false,
            };
            _baseUrlBox.Items.AddRange(new object[]
            {
                "http://localhost:11434/v1",          // Ollama (local)
                "https://integrate.api.nvidia.com/v1", // NVIDIA
                "https://openrouter.ai/api/v1",        // OpenRouter
                "https://api.groq.com/openai/v1",      // Groq
                "https://api.deepseek.com/v1",         // DeepSeek
            });
            _baseUrlBox.Text = "http://localhost:11434/v1";
            _keyToggle = FlatButton("Show", false);
            _keyToggle.MinimumSize = new Size(48, 24);
            _keyToggle.Padding = new Padding(8, 0, 8, 0);
            _keyToggle.Margin = new Padding(8, 0, 0, 0);
            _keyToggle.Click += (s2, e2) =>
            {
                _keyBox.UseSystemPasswordChar = !_keyBox.UseSystemPasswordChar;
                _keyToggle.Text = _keyBox.UseSystemPasswordChar ? "Show" : "Hide";
            };
            _apiLabel = SettingsLabel("API:");
            _apiLabel.Visible = false;
            _apiBox = new ComboBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, 0, 8),
                DropDownStyle = ComboBoxStyle.DropDownList,
                DropDownWidth = 200,
                Font = UiFont,
                Visible = false,
            };
            _apiBox.Items.AddRange(new object[] { "Chat Completions", "Responses" });
            _apiBox.SelectedIndex = 0;
            _modelLabel = SettingsLabel("Model:");
            _modelLabel.Margin = new Padding(0, 0, 12, 0);
            _modelBox = new TextBox
            {
                Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0),
                Text = "gemini-2.5-flash",
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            var keyRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 8),
            };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            keyRow.Controls.Add(_keyBox, 0, 0);
            keyRow.Controls.Add(_keyToggle, 1, 0);
            _connectionRows.Controls.Add(providerLabel, 0, 0);
            _connectionRows.Controls.Add(_providerBox, 1, 0);
            _connectionRows.Controls.Add(keyLabel, 0, 1);
            _connectionRows.Controls.Add(keyRow, 1, 1);
            _connectionRows.Controls.Add(_baseUrlLabel, 0, 2);
            _connectionRows.Controls.Add(_baseUrlBox, 1, 2);
            _connectionRows.Controls.Add(_apiLabel, 0, 3);
            _connectionRows.Controls.Add(_apiBox, 1, 3);
            _connectionRows.Controls.Add(_modelLabel, 0, 4);
            _connectionRows.Controls.Add(_modelBox, 1, 4);
            _settingsLabels = new[] { providerLabel, keyLabel, _baseUrlLabel, _apiLabel, _modelLabel };
            _settingsEditors = new Control[] { _providerBox, keyRow, _baseUrlBox, _apiBox, _modelBox };
            _connectionRows.SizeChanged += (s, e) => LayoutTopRows(_shownProvider != "gemini");
            settings.Controls.Add(_connectionRows, 0, 1);
            border.Controls.Add(settings);
            top.Controls.Add(border, 0, 1);
            return top;
        }

        private static Label SettingsLabel(string text)
        {
            return new Label
            {
                Text = text,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Font = UiFont,
                ForeColor = MutedText,
                Margin = new Padding(0, 0, 12, 8),
            };
        }

        /// <summary>Use aligned columns normally and stacked, full-width
        /// editors in a narrow pane. Hidden provider rows consume no space.</summary>
        private void LayoutTopRows(bool openAi)
        {
            if (_settingsEditors == null || _connectionRows.ClientSize.Width == 0) return;
            int gap = Math.Max(1, (int)Math.Round(8 * DeviceDpi / 96f));
            int labelGap = Math.Max(1, (int)Math.Round(12 * DeviceDpi / 96f));
            int labelWidth = 0;
            foreach (var label in _settingsLabels)
                labelWidth = Math.Max(labelWidth, label.PreferredWidth);
            int editorWidth = Math.Max(
                TextRenderer.MeasureText("Anthropic (Claude)", _providerBox.Font).Width,
                TextRenderer.MeasureText("Chat Completions", _apiBox.Font).Width)
                + SystemInformation.VerticalScrollBarWidth + labelGap;
            bool stacked = _connectionRows.ClientSize.Width < labelWidth + labelGap + editorWidth;
            // Include DPI in the key so spacing updates on a monitor change.
            int layout = DeviceDpi * 4 + (stacked ? 1 : 0) + (openAi ? 2 : 0);
            if (_connectionLayout == layout) return;
            _connectionLayout = layout;
            _connectionRows.SuspendLayout();
            try
            {
                // Temporarily allow both shapes while relocating the existing
                // controls; no controls or provider state are recreated.
                _connectionRows.ColumnCount = 2;
                _connectionRows.RowCount = 10;
                _connectionRows.ColumnStyles.Clear();
                _connectionRows.RowStyles.Clear();
                if (!stacked)
                    _connectionRows.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                _connectionRows.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                for (int i = 0; i < _settingsLabels.Length; i++)
                {
                    int labelRow = stacked ? i * 2 : i;
                    int editorRow = stacked ? labelRow + 1 : i;
                    _connectionRows.SetCellPosition(_settingsLabels[i], new TableLayoutPanelCellPosition(0, labelRow));
                    _connectionRows.SetCellPosition(_settingsEditors[i], new TableLayoutPanelCellPosition(stacked ? 0 : 1, editorRow));
                    int after = i == _settingsLabels.Length - 1 ? 0 : gap;
                    _settingsLabels[i].Margin = stacked
                        ? new Padding(0, 0, 0, gap)
                        : new Padding(0, 0, labelGap, after);
                    _settingsEditors[i].Margin = new Padding(0, 0, 0, after);
                    bool hidden = !openAi && (i == 2 || i == 3);
                    _connectionRows.RowStyles.Add(new RowStyle(hidden ? SizeType.Absolute : SizeType.AutoSize, 0));
                    if (stacked)
                        _connectionRows.RowStyles.Add(new RowStyle(hidden ? SizeType.Absolute : SizeType.AutoSize, 0));
                }
                _connectionRows.ColumnCount = stacked ? 1 : 2;
                _connectionRows.RowCount = stacked ? 10 : 5;
            }
            finally
            {
                _connectionRows.ResumeLayout(true);
            }
        }

        private Panel BuildChatSection()
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                MinimumSize = new Size(0, 128),
                Margin = new Padding(0, 0, 0, 12),
                BackColor = PaneBack,
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var heading = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 8),
            };
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            heading.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            heading.Controls.Add(GroupHeader("Conversation"), 0, 0);
            _clearBtn = FlatButton("Clear", false);
            _clearBtn.MinimumSize = new Size(56, 28);
            _clearBtn.Padding = new Padding(8, 2, 8, 2);
            _clearBtn.BackColor = PaneBack;
            _clearBtn.ForeColor = MutedText;
            _clearBtn.FlatAppearance.BorderSize = 0;
            _clearBtn.Click += (s, e) =>
            {
                _history.Clear();
                _geminiClient?.ClearHistory();
                _openAiClient?.ClearHistory();
                SetStatus("Chat cleared.");
            };
            heading.Controls.Add(_clearBtn, 1, 0);
            panel.Controls.Add(heading, 0, 0);

            var border = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0),
                Padding = new Padding(1),
                BackColor = BtnBorder,
            };
            var surface = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
                BackColor = Color.White,
            };
            _history = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.White,
                Font = ChatFont,
                DetectUrls = false,
                BorderStyle = BorderStyle.None,
            };
            surface.Controls.Add(_history);
            border.Controls.Add(surface);
            panel.Controls.Add(border, 0, 1);
            return panel;
        }

        private Panel BuildInputSection()
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
                BackColor = PaneBack,
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            panel.RowStyles.Add(new RowStyle(SizeType.Absolute, 80));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            panel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var border = new Panel
            {
                Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 0, 8),
                Padding = new Padding(1),
                BackColor = BtnBorder,
            };
            var surface = new Panel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(8),
                BackColor = Color.White,
            };
            _input = new TextBox
            {
                Multiline = true,
                Dock = DockStyle.Fill,
                Font = ChatFont,
                BorderStyle = BorderStyle.None,
                ScrollBars = ScrollBars.Vertical,
            };
            _input.KeyDown += OnInputKeyDown;
            surface.Controls.Add(_input);
            border.Controls.Add(surface);
            panel.Controls.Add(border, 0, 0);
            var actions = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            _planBtn = FlatButton("Plan", false);
            _planBtn.Margin = new Padding(0, 0, 8, 0);
            _planBtn.Click += async (s, e) => await PlanCurrentAsync();
            _sendBtn = FlatButton("Send", true);
            _sendBtn.MinimumSize = new Size(96, 32);
            _sendBtn.Click += async (s, e) => await SendCurrentAsync();
            actions.Controls.Add(_planBtn, 1, 0);
            actions.Controls.Add(_sendBtn, 2, 0);
            panel.Controls.Add(actions, 0, 1);
            var hint = new Label
            {
                Text = "Enter to send  ·  Shift+Enter for a new line  ·  Plan = draft steps first",
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0, 8, 0, 0),
                ForeColor = MutedText,
                Font = HintFont,
            };
            // Constrain wrapping to the actual cell width, including at high
            // DPI, instead of clipping a long hint in a fixed-height label.
            panel.SizeChanged += (s, e) =>
                hint.MaximumSize = new Size(Math.Max(1, panel.ClientSize.Width), 0);
            panel.Controls.Add(hint, 0, 2);
            return panel;
        }

        private Panel BuildStatusSection()
        {
            var panel = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 12, 0, 0),
                BackColor = PaneBack,
            };
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            panel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            _statusDot = new Label
            {
                Text = "\u25CF",
                AutoSize = true,
                Anchor = AnchorStyles.Top | AnchorStyles.Left,
                Margin = new Padding(0, 0, 8, 0),
                ForeColor = DotIdle,
                Font = HintFont,
            };
            _status = new Label
            {
                AutoSize = true,
                Dock = DockStyle.Top,
                Margin = new Padding(0),
                ForeColor = MutedText,
                Font = HintFont,
            };
            panel.SizeChanged += (s, e) =>
                _status.MaximumSize = new Size(Math.Max(1, panel.ClientSize.Width
                    - _statusDot.PreferredWidth - _statusDot.Margin.Horizontal), 0);
            panel.Controls.Add(_statusDot, 0, 0);
            panel.Controls.Add(_status, 1, 0);
            return panel;
        }

        // ---------------- Behaviour (unchanged logic) ----------------

        private void OnSaveKey(object sender, EventArgs e)
        {
            CaptureBoxes();
            WriteEnv("SWAI_PROVIDER", _shownProvider == "gemini" ? "gemini" : "preset:" + _shownProvider);
            WriteEnv("GEMINI_API_KEY", _geminiKey);
            WriteEnv("SWAI_GEMINI_MODEL", _geminiModel);
            foreach (var p in Presets)
            {
                if (p.Id == "gemini") continue;
                var slot = SlotFor(p.Id);
                string pre = "SWAI_P_" + p.Id.ToUpperInvariant() + "_";
                WriteEnv(pre + "KEY", slot.Key);
                WriteEnv(pre + "MODEL", slot.Model);
                WriteEnv(pre + "URL", slot.Base);
                WriteEnv(pre + "API", slot.Api);
            }
            // Legacy single-slot mirrors (external tools read these).
            WriteEnv("OPENAI_API_KEY", _openAiKey);
            WriteEnv("SWAI_OPENAI_MODEL", _openAiModel);
            WriteEnv("SWAI_BASE_URL", _openAiBase);
            WriteEnv("SWAI_API_TYPE", _openAiApi);
            _geminiClient = null; // rebuild with the saved settings on next send
            _openAiClient = null;
            SetStatus("Settings saved.");
        }

        private static string ReadEnv(string name)
        {
            return System.Environment.GetEnvironmentVariable(name, System.EnvironmentVariableTarget.User)
                   ?? System.Environment.GetEnvironmentVariable(name, System.EnvironmentVariableTarget.Process);
        }

        private static void WriteEnv(string name, string value)
        {
            System.Environment.SetEnvironmentVariable(name, value, System.EnvironmentVariableTarget.User);
            System.Environment.SetEnvironmentVariable(name, value, System.EnvironmentVariableTarget.Process);
        }

        /// <summary>Stash the boxes into the fields of the provider they show.</summary>
        private void CaptureBoxes()
        {
            if (_shownProvider != "gemini")
            {
                _openAiKey = _keyBox.Text.Trim();
                _openAiModel = _modelBox.Text.Trim();
                _openAiBase = _baseUrlBox.Text.Trim();
                _openAiApi = _apiBox.SelectedIndex == 1 ? "responses" : "chat";
            }
            else
            {
                _geminiKey = _keyBox.Text.Trim();
                _geminiModel = _modelBox.Text.Trim();
            }
            StashCurrentSlot();
        }

        /// <summary>Fill the boxes from the selected provider's fields.</summary>
        private void ApplyProviderToBoxes()
        {
            int idx = _providerBox.SelectedIndex;
            var preset = idx >= 0 && idx < Presets.Length ? Presets[idx] : Presets[0];
            bool openAi = preset.Id != "gemini";
            if (openAi && _shownProvider != preset.Id) LoadSlot(preset.Id);
            _shownProvider = preset.Id;
            _keyBox.Text = openAi ? _openAiKey : _geminiKey;
            _modelBox.Text = openAi ? _openAiModel : _geminiModel;
            _baseUrlBox.Text = _openAiBase;
            _apiBox.SelectedIndex = _openAiApi == "responses" ? 1 : 0;
            _baseUrlLabel.Visible = openAi;
            _baseUrlBox.Visible = openAi;
            _apiLabel.Visible = openAi;
            _apiBox.Visible = openAi;
            LayoutTopRows(openAi);
        }

        private void RefreshStatus()
        {
            if (_shownProvider != "gemini")
            {
                var p = PresetById(_shownProvider);
                if (_openAiBase.Length == 0)
                    SetStatus(p.Name + ": set a Base URL (Ollama: http://localhost:11434/v1).");
                else if (_openAiKey.Length == 0 && _shownProvider != "ollama")
                    SetStatus(p.Name + ": paste your API key above and press Save.");
                else
                    SetStatus("Ready - " + p.Name + " (" + _openAiBase + ").");
            }
            else
                SetStatus(_geminiKey.Length == 0
                    ? "Paste your Gemini API key above and press Save."
                    : "Ready.");
        }

        private void OnProviderChanged(object sender, EventArgs e)
        {
            if (_suppressProviderEvent) return;
            CaptureBoxes(); // keep whatever was typed for the provider being left
            ApplyProviderToBoxes();
            RefreshStatus();
        }

        private void OnInputKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter && !e.Shift)
            {
                e.SuppressKeyPress = true;
                var _ = SendCurrentAsync();
            }
        }

        private async System.Threading.Tasks.Task SendCurrentAsync()
        {
            if (_busy) return;
            string text = _input.Text.Trim();
            if (text.Length == 0) return;

            CaptureBoxes();
            bool openAi = _shownProvider != "gemini";
            if (!openAi && _geminiKey.Length == 0)
            {
                AppendLine("Set your Gemini API key first (top of this pane), then press Save.", Destructive, false);
                return;
            }
            if (openAi && _openAiModel.Length == 0)
            {
                AppendLine("Type the model name first. Each provider preset suggests one in the Model box - you can replace it with any model the provider serves.", Destructive, false);
                return;
            }
            if (_commands == null)
            {
                AppendLine("Pane is not connected to SolidWorks yet.", Destructive, false);
                return;
            }

            EnsureActiveClient();
            AppendLine("You: " + text, UserBlue, false);
            _input.Clear();
            _traceCollector = new System.Collections.Generic.List<string>();
            string journalResult = null;
            _busy = true;
            _sendBtn.Enabled = false;
            _sendBtn.Text = "Sending...";
            SetStatus("Thinking...");
            try
            {
                string reply = openAi ? await _openAiClient.SendAsync(text)
                                      : await _geminiClient.SendAsync(text);
                AppendLine("AI: " + reply, Color.Black, false);
                journalResult = reply;
                SetStatus("Ready.");
            }
            catch (Exception ex)
            {
                AppendLine("Error: " + ex.Message, Destructive, false);
                journalResult = "Error: " + ex.Message;
                SetStatus("Error - see above.");
            }
            finally
            {
                if (journalResult != null)
                {
                    string entry = "Request: " + Truncate(text, 300) + "\n"
                        + (_traceCollector != null && _traceCollector.Count > 0
                            ? "Tools: " + string.Join("; ", _traceCollector.ToArray()) + "\n" : "")
                        + "Result: " + Truncate(journalResult, 500);
                    PaneMemory.Append(entry);
                    _memoryTail = PaneMemory.LoadTail();
                    if (_geminiClient != null) _geminiClient.MemoryContext = _memoryTail;
                    if (_openAiClient != null) _openAiClient.MemoryContext = _memoryTail;
                }
                _traceCollector = null;
                _busy = false;
                if (!_paneGone) { _sendBtn.Enabled = true; _sendBtn.Text = "Send"; }
            }
        }

        /// <summary>Planner (mode "plan with approval"): turn the casual
        /// text in the input box into a precise step-by-step plan via a
        /// stateless no-tools completion, show it in the conversation AND
        /// load it back into the input box - the user reviews/edits it
        /// there and presses Send to execute it through the normal loop.</summary>
        private async System.Threading.Tasks.Task PlanCurrentAsync()
        {
            if (_busy) return;
            string text = _input.Text.Trim();
            if (text.Length == 0) return;

            CaptureBoxes();
            bool openAi = _shownProvider != "gemini";
            if (!openAi && _geminiKey.Length == 0)
            {
                AppendLine("Set your Gemini API key first (top of this pane), then press Save.", Destructive, false);
                return;
            }
            if (openAi && _openAiModel.Length == 0)
            {
                AppendLine("Type the model name first. Each provider preset suggests one in the Model box.", Destructive, false);
                return;
            }
            if (_commands == null)
            {
                AppendLine("Pane is not connected to SolidWorks yet.", Destructive, false);
                return;
            }

            EnsureActiveClient();
            AppendLine("You (plan): " + text, UserBlue, false);
            _busy = true;
            _sendBtn.Enabled = false;
            _planBtn.Enabled = false;
            SetStatus("Planning...");
            try
            {
                string mem = PaneMemory.LoadTail(2000);
                string context = (mem.Length > 0 ? "[Memory - previous work]\n" + mem + "\n" : "")
                                 + Planner.BuildContext(ExecuteTool);
                string userMsg = Planner.BuildUserMessage(text, context);
                string plan = openAi
                    ? await _openAiClient.CompleteTextAsync(Planner.Instruction, userMsg)
                    : await _geminiClient.CompleteTextAsync(Planner.Instruction, userMsg);
                if (string.IsNullOrWhiteSpace(plan))
                {
                    AppendLine("The planner returned an empty plan. Wait a few seconds and try again.", Destructive, false);
                    SetStatus("Error - see above.");
                    return;
                }
                AppendLine("Plan: " + plan, Color.Black, false);
                _input.Text = StripMarkdown(plan);
                SetStatus("Plan ready - review or edit it in the box, then press Send to execute.");
            }
            catch (Exception ex)
            {
                AppendLine("Error: " + ex.Message, Destructive, false);
                SetStatus("Error - see above.");
            }
            finally
            {
                _busy = false;
                _sendBtn.Enabled = true;
                if (!_paneGone) _planBtn.Enabled = true;
            }
        }

        /// <summary>Tool trace: show it in the conversation and keep the
        /// outcome lines ("tool: x -> ok / FAILED: ...") for the journal.</summary>
        private void OnTrace(string trace)
        {
            AppendLine("  " + trace, MutedText, false);
            if (_traceCollector != null && trace.Contains("->")) _traceCollector.Add(trace);
        }

        private static string Truncate(string text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            text = text.Replace("\r", " ").Replace("\n", " ");
            return text.Length <= max ? text : text.Substring(0, max) + "...";
        }

        private void EnsureActiveClient()
        {
            if (_shownProvider != "gemini")
            {
                string sig = _openAiKey + "|" + _openAiBase + "|" + _openAiModel + "|" + _openAiApi;
                if (_openAiClient != null && _openAiBuiltFor == sig) return;
                _openAiBuiltFor = sig;
                _openAiClient = new OpenAiChatClient(_openAiKey, _openAiBase, _openAiModel, _openAiApi, ExecuteTool, OnTrace);
                _openAiClient.MemoryContext = _memoryTail;
            }
            else
            {
                string sig = _geminiKey + "|" + _geminiModel;
                if (_geminiClient != null && _geminiBuiltFor == sig) return;
                _geminiBuiltFor = sig;
                _geminiClient = new GeminiChatClient(_geminiKey, _geminiModel, ExecuteTool, OnTrace);
                _geminiClient.MemoryContext = _memoryTail;
            }
        }

        /// <summary>Run one bridge action on the SW main thread; return its result dict.</summary>
        protected override void Dispose(bool disposing)
        {
            _paneGone = true;
            base.Dispose(disposing);
        }

        private Dictionary<string, object> ExecuteTool(string action, Dictionary<string, object> args)
        {
            if (_paneGone)
                return new Dictionary<string, object> { { "ok", false },
                    { "error", "The chat pane was closed; execution stopped." } };
            if (args == null) args = new Dictionary<string, object>();
            Func<object> work = () =>
            {
                // Overwrite confirmation (pane only): whenever save_as /
                // export_file targets an existing file, the USER decides -
                // even if the model passed overwrite=true on its own. This
                // runs on the UI thread (dispatcher), so the dialog is modal
                // to SolidWorks. The bridge/MCP path has no popup; it keeps
                // the flag rule (refuse unless overwrite=true).
                if ((action == "save_as" || action == "export_file" || action == "make_drawing")
                    && args.ContainsKey("path") && args["path"] is string
                    && System.IO.File.Exists((string)args["path"]))
                {
                    string target = (string)args["path"];
                    var answer = MessageBox.Show(this,
                        "The file already exists:\n" + target + "\n\nOverwrite it?",
                        "SolidWorks AI Bridge - confirm overwrite",
                        MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                        MessageBoxDefaultButton.Button2);
                    if (answer != DialogResult.Yes)
                        return new Dictionary<string, object> { { "ok", false },
                            { "error", "The user declined to overwrite '" + target
                                       + "'. The file was NOT replaced. Ask for a different file name." } };
                    args["overwrite"] = true;
                }
                return _commands.Execute(action, args);
            };
            object result = _dispatcher != null ? _dispatcher.Invoke(work) : work();
            return result as Dictionary<string, object>
                   ?? new Dictionary<string, object> { { "ok", false }, { "error", "Unexpected result type." } };
        }

        private void AppendLine(string text, Color color, bool bold)
        {
            if (_paneGone || _history == null) return;
            text = StripMarkdown(text);
            bool rtl = IsRtlDominant(text);
            _history.SelectionStart = _history.TextLength;
            _history.SelectionLength = 0;
            _history.SelectionColor = color;
            _history.SelectionFont = bold ? ChatBoldFont : ChatFont;
            int start = _history.TextLength;
            _history.AppendText(text + "\r\n");
            // Give the new paragraph an explicit direction (Persian replies
            // RTL + right-aligned, everything else LTR + left) so embedded
            // numbers and Latin words stop jumping around inside the line.
            SetParagraphDirection(start, Math.Max(0, _history.TextLength - 2 - start), rtl);
            _history.SelectionStart = _history.TextLength;
            _history.ScrollToCaret();
        }

        /// <summary>The pane is a plain-text surface: markdown emphasis/code
        /// markers from the model would show literally, so drop them.</summary>
        private static string StripMarkdown(string text)
        {
            return text.Replace("**", "").Replace("__", "").Replace("`", "");
        }

        /// <summary>True when Arabic-script characters (Persian/Arabic) at
        /// least match the Latin letters - i.e. the line reads as Persian.</summary>
        private static bool IsRtlDominant(string text)
        {
            int rtl = 0, lat = 0;
            foreach (char c in text)
            {
                if ((c >= '\u0590' && c <= '\u08FF') || (c >= '\uFB1D' && c <= '\uFEFC')) rtl++;
                else if ((c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z')) lat++;
            }
            return rtl > 0 && rtl >= lat;
        }

        // RichEdit paragraph direction (PARAFORMAT2 / EM_SETPARAFORMAT).
        private const int EmSetParaFormat = 0x0447;
        private const uint PfmRtlPara = 0x00010000;
        private const uint PfmAlignment = 0x00000008;
        private const short PfaLeft = 1;
        private const short PfaRight = 2;

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private struct ParaFormat2
        {
            public int cbSize;
            public uint dwMask;
            public short wNumbering;
            public short wEffects; // bit 0 (RFE_RTLPARA) = right-to-left paragraph
            public int dxStartIndent;
            public int dxRightIndent;
            public int dxOffset;
            public short wAlignment;
            public short cTabCount;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public int[] rgxTabs;
            public int dySpaceBefore;
            public int dySpaceAfter;
            public int dyLineSpacing;
            public short sStyle;
            public byte bLineSpacingRule;
            public byte bOutlineLevel;
            public short wShadingWeight;
            public short wShadingStyle;
            public short wNumberingStart;
            public short wNumberingStyle;
            public short wNumberingTab;
            public short wBorderSpace;
            public short wBorderWidth;
            public short wBorders;
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, ref ParaFormat2 lParam);

        private void SetParagraphDirection(int start, int length, bool rtl)
        {
            try
            {
                _history.SelectionStart = start;
                _history.SelectionLength = length;
                var pf = new ParaFormat2
                {
                    cbSize = Marshal.SizeOf(typeof(ParaFormat2)),
                    dwMask = PfmRtlPara | PfmAlignment,
                    wEffects = (short)(rtl ? 1 : 0),
                    wAlignment = rtl ? PfaRight : PfaLeft,
                    rgxTabs = new int[32],
                };
                SendMessage(_history.Handle, EmSetParaFormat, IntPtr.Zero, ref pf);
            }
            catch { /* formatting only - never let it break the chat */ }
        }

        private void SetStatus(string text)
        {
            if (_paneGone) return;
            if (_status != null) _status.Text = text;
            if (_statusDot != null)
            {
                if (text.StartsWith("Ready")) _statusDot.ForeColor = DotReady;
                else if (text.StartsWith("Thinking") || text.StartsWith("Planning")) _statusDot.ForeColor = DotBusy;
                else if (text.StartsWith("Error")) _statusDot.ForeColor = Destructive;
                else _statusDot.ForeColor = DotIdle;
            }
        }
    }
}
