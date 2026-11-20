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
    /// SWAI_GEMINI_MODEL, SWAI_OPENAI_MODEL) - never in code or files.
    /// UI text is English on purpose (the user's standing preference for tooling).
    ///
    /// Visual design (2026-11-20): tokens from the ui-ux-pro-max design
    /// system ("Professional navy + blue CTA", adapted - see the project's
    /// design-system/solidworks-ai-chat/MASTER.md): Segoe UI throughout, a
    /// navy title band, slate group headers, white card surfaces, semantic
    /// muted/destructive colors, and the blue primary Send button.
    /// </summary>
    public class ChatPaneControl : UserControl
    {
        // Design tokens (ui-ux-pro-max "Professional navy + blue CTA",
        // adapted to sit natively in SolidWorks' light task pane - see
        // design-system/solidworks-ai-chat/MASTER.md in the project repo).
        private static readonly Color PaneBack = Color.FromArgb(248, 250, 252);   // #F8FAFC
        private static readonly Color TitleBack = Color.FromArgb(15, 23, 42);     // #0F172A navy band
        private static readonly Color TitleText = Color.FromArgb(248, 250, 252);  // #F8FAFC
        private static readonly Color GroupBack = Color.FromArgb(232, 236, 241);  // #E8ECF1
        private static readonly Color GroupText = Color.FromArgb(15, 23, 42);     // #0F172A
        private static readonly Color Accent = Color.FromArgb(3, 105, 161);       // #0369A1
        private static readonly Color AccentHover = Color.FromArgb(7, 89, 133);   // #075985
        private static readonly Color AccentBorder = Color.FromArgb(12, 74, 110); // #0C4A6E
        private static readonly Color BtnBack = Color.White;                      // card
        private static readonly Color BtnHover = Color.FromArgb(232, 236, 241);   // #E8ECF1
        private static readonly Color BtnBorder = Color.FromArgb(203, 213, 225);  // #CBD5E1
        private static readonly Color UserBlue = Color.FromArgb(3, 105, 161);      // = Accent
        private static readonly Color MutedText = Color.FromArgb(71, 85, 105);    // #475569
        private static readonly Color Destructive = Color.FromArgb(220, 38, 38);  // #DC2626
        private static readonly Color DotReady = Color.FromArgb(22, 163, 74);     // #16A34A
        private static readonly Color DotBusy = Color.FromArgb(217, 119, 6);      // #D97706
        private static readonly Color DotIdle = Color.FromArgb(148, 163, 184);    // #94A3B8

        private static readonly Font UiFont = new Font("Segoe UI", 9f);
        private static readonly Font BoldFont = new Font("Segoe UI", 9f, FontStyle.Bold);
        private static readonly Font GroupFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private static readonly Font TitleFont = new Font("Segoe UI", 10f, FontStyle.Bold);
        private static readonly Font ChatFont = new Font("Segoe UI", 9.5f);
        private static readonly Font HintFont = new Font("Segoe UI", 8f);

        private ISldWorks _sw;
        private MainThreadDispatcher _dispatcher;
        private Commands _commands;
        private GeminiChatClient _geminiClient;
        private OpenAiChatClient _openAiClient;
        private string _geminiBuiltFor; // "key|model" the live Gemini client was built with
        private string _openAiBuiltFor; // "key|base|model|api" for the OpenAI client
        private bool _busy;

        // Per-provider settings; the boxes always show the active provider's.
        private string _shownProvider = "gemini";
        private bool _suppressProviderEvent;
        private string _geminiKey = "", _geminiModel = "gemini-2.5-flash";
        private string _openAiKey = "", _openAiModel = "", _openAiBase = "http://localhost:11434/v1";
        private string _openAiApi = "chat"; // "chat" (Chat Completions) or "responses" (Responses API)

        private TableLayoutPanel _root;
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
            _openAiKey = ReadEnv("OPENAI_API_KEY") ?? "";
            _openAiModel = ReadEnv("SWAI_OPENAI_MODEL") ?? "";
            _openAiBase = ReadEnv("SWAI_BASE_URL") ?? "http://localhost:11434/v1";
            _openAiApi = ReadEnv("SWAI_API_TYPE") ?? "chat";
            bool openAi = string.Equals(ReadEnv("SWAI_PROVIDER"), "openai", StringComparison.OrdinalIgnoreCase);
            _providerBox.SelectedIndexChanged += OnProviderChanged;
            _suppressProviderEvent = true;
            _providerBox.SelectedIndex = openAi ? 1 : 0;
            _suppressProviderEvent = false;
            ApplyProviderToBoxes();

            AppendLine("Type a request and press Send (Enter). Example: \"Build a plate 100x80x8 mm, then report its volume.\"",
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
                b.ForeColor = Color.Black;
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
                Text = "  \u25BE  " + text, // small down-triangle, like a rollout header
                Dock = DockStyle.Top,
                Height = 20,
                BackColor = GroupBack,
                ForeColor = GroupText,
                Font = GroupFont,
                TextAlign = ContentAlignment.MiddleLeft,
            };
        }

        private void BuildUi()
        {
            Dock = DockStyle.Fill;
            MinimumSize = new Size(280, 400);
            Size = new Size(330, 640);
            BackColor = PaneBack;
            Font = UiFont;

            _root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = PaneBack,
            };
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 172));
            _root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            _root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            Controls.Add(_root);

            _root.Controls.Add(BuildTopSection(), 0, 0);
            _root.Controls.Add(BuildChatSection(), 0, 1);
            _root.Controls.Add(BuildInputSection(), 0, 2);
        }

        private Panel BuildTopSection()
        {
            var top = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };

            // Rows area first (Dock Fill), then the docked-top bars stack above it.
            var rows = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };
            var providerLabel = new Label { Text = "Provider:", Location = new Point(6, 9), Size = new Size(66, 18), AutoSize = true };
            _providerBox = new ComboBox
            {
                Location = new Point(84, 6),
                Size = new Size(170, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = UiFont,
            };
            _providerBox.Items.AddRange(new object[] { "Gemini", "OpenAI-compatible" });
            // No SelectedIndex here and no event hookup: Initialize attaches
            // the handler and picks the saved provider (avoids the handler
            // firing mid-construction, before the other boxes exist).
            _saveBtn = FlatButton("Save", false);
            _saveBtn.Size = new Size(56, 23);
            _saveBtn.Click += OnSaveKey;
            var keyLabel = new Label { Text = "API Key:", Location = new Point(6, 35), Size = new Size(66, 18), AutoSize = true };
            _keyBox = new TextBox
            {
                Location = new Point(84, 32),
                Size = new Size(140, 21),
                UseSystemPasswordChar = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            _baseUrlLabel = new Label { Text = "Base URL:", Location = new Point(6, 61), Size = new Size(66, 18), AutoSize = true, Visible = false };
            _baseUrlBox = new ComboBox
            {
                Location = new Point(84, 58),
                Size = new Size(170, 21),
                DropDownStyle = ComboBoxStyle.DropDown, // editable: presets or a typed URL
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
            _keyToggle.Size = new Size(56, 23);
            _keyToggle.Location = new Point(240, 31);
            _keyToggle.Click += (s2, e2) =>
            {
                _keyBox.UseSystemPasswordChar = !_keyBox.UseSystemPasswordChar;
                _keyToggle.Text = _keyBox.UseSystemPasswordChar ? "Show" : "Hide";
            };
            _apiLabel = new Label { Text = "API:", Location = new Point(6, 87), Size = new Size(66, 18), AutoSize = true, Visible = false };
            _apiBox = new ComboBox
            {
                Location = new Point(84, 84),
                Size = new Size(170, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = UiFont,
                Visible = false,
            };
            _apiBox.Items.AddRange(new object[] { "Chat Completions", "Responses" });
            _apiBox.SelectedIndex = 0;
            _modelLabel = new Label { Text = "Model:", Location = new Point(6, 61), Size = new Size(66, 18), AutoSize = true };
            _modelBox = new TextBox
            {
                Location = new Point(84, 58),
                Size = new Size(170, 21),
                Text = "gemini-2.5-flash",
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            _statusDot = new Label
            {
                Text = "\u25CF", // filled circle
                Location = new Point(6, 85),
                Size = new Size(14, 14),
                ForeColor = DotIdle,
                Font = UiFont,
            };
            _status = new Label
            {
                Location = new Point(22, 84),
                Size = new Size(300, 26),
                ForeColor = MutedText,
                Font = UiFont,
            };
            rows.Controls.AddRange(new Control[]
                { providerLabel, _providerBox, _saveBtn, keyLabel, _keyBox, _keyToggle,
                  _baseUrlLabel, _baseUrlBox, _apiLabel, _apiBox,
                  _modelLabel, _modelBox, _statusDot, _status });
            rows.Resize += (s, e) =>
            {
                int full = rows.ClientSize.Width;
                if (full < 200) return;
                int w = Math.Min(full, 640); // a very wide pane should not stretch the form endlessly
                _saveBtn.Location = new Point(w - 62, 5);
                _providerBox.Width = Math.Max(60, w - 84 - 68);
                _keyToggle.Location = new Point(w - 62, 31);
                _keyBox.Width = Math.Max(60, w - 84 - 68);
                _baseUrlBox.Width = Math.Max(60, w - 84 - 6);
                _apiBox.Width = Math.Min(240, Math.Max(60, w - 84 - 6));
                _modelBox.Width = Math.Max(60, w - 84 - 6);
                _status.Width = w - 26;
            };
            top.Controls.Add(rows);

            top.Controls.Add(GroupHeader("Connection"));

            var strip = new Panel { Dock = DockStyle.Top, Height = 2, BackColor = Accent };
            top.Controls.Add(strip);

            var titleBand = new Panel { Dock = DockStyle.Top, Height = 28, BackColor = TitleBack };
            var logo = new Label
            {
                Text = "AI",
                Location = new Point(6, 3),
                Size = new Size(22, 22),
                BackColor = Accent,
                ForeColor = Color.White,
                Font = new Font("Segoe UI", 8f, FontStyle.Bold),
                TextAlign = ContentAlignment.MiddleCenter,
            };
            var title = new Label
            {
                Text = "SolidWorks AI Chat",
                Location = new Point(34, 4),
                Size = new Size(220, 20),
                ForeColor = TitleText,
                Font = TitleFont,
            };
            _clearBtn = FlatButton("Clear", false);
            _clearBtn.Size = new Size(52, 22);
            _clearBtn.Click += (s, e) =>
            {
                _history.Clear();
                _geminiClient?.ClearHistory();
                _openAiClient?.ClearHistory();
                SetStatus("Chat cleared.");
            };
            titleBand.Controls.AddRange(new Control[] { logo, title, _clearBtn });
            titleBand.Resize += (s, e) =>
            {
                int w = titleBand.ClientSize.Width;
                if (w < 200) return;
                _clearBtn.Location = new Point(w - 58, 3);
            };
            top.Controls.Add(titleBand);
            LayoutTopRows(false);
            return top;
        }

        /// <summary>Positions the Model/Status rows and sizes the whole top
        /// section for the visible rows: in Gemini mode the Base URL / API
        /// rows are hidden, so Model and Status move up and the section
        /// shrinks instead of leaving the status text pressed against the
        /// Conversation header.</summary>
        private void LayoutTopRows(bool openAi)
        {
            int modelY = openAi ? 110 : 58;
            int statusY = modelY + 26;
            if (_modelLabel != null) _modelLabel.Location = new Point(6, modelY + 3);
            if (_modelBox != null) _modelBox.Location = new Point(84, modelY);
            if (_statusDot != null) _statusDot.Location = new Point(6, statusY + 1);
            if (_status != null) _status.Location = new Point(22, statusY);
            if (_root != null && _root.RowStyles.Count > 0)
                _root.RowStyles[0].Height = 50 + statusY + 26 + 8;
        }

        private Panel BuildChatSection()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };
            _history = new RichTextBox
            {
                Dock = DockStyle.Fill,
                ReadOnly = true,
                BackColor = Color.White,
                Font = ChatFont,
                DetectUrls = false,
                BorderStyle = BorderStyle.FixedSingle,
            };
            panel.Controls.Add(_history);
            panel.Controls.Add(GroupHeader("Conversation"));
            return panel;
        }

        private Panel BuildInputSection()
        {
            var panel = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };
            var inputRow = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                Height = 46,
                ColumnCount = 3,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(4, 4, 4, 0),
                BackColor = PaneBack,
            };
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 64));
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            _input = new TextBox
            {
                Multiline = true,
                Dock = DockStyle.Fill,
                Font = ChatFont,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _input.KeyDown += OnInputKeyDown;
            _planBtn = FlatButton("Plan", false);
            _planBtn.Dock = DockStyle.Fill;
            _planBtn.Margin = new Padding(4, 0, 0, 0);
            _planBtn.Click += async (s, e) => await PlanCurrentAsync();
            _sendBtn = FlatButton("Send", true);
            _sendBtn.Dock = DockStyle.Fill;
            _sendBtn.Margin = new Padding(4, 0, 0, 0);
            _sendBtn.Click += async (s, e) => await SendCurrentAsync();
            inputRow.Controls.Add(_input, 0, 0);
            inputRow.Controls.Add(_planBtn, 1, 0);
            inputRow.Controls.Add(_sendBtn, 2, 0);
            panel.Controls.Add(inputRow);
            var hint = new Label
            {
                Text = "Enter to send  ·  Shift+Enter for a new line  ·  Plan = draft steps first",
                Location = new Point(6, 50),
                Size = new Size(280, 14),
                ForeColor = MutedText,
                Font = HintFont,
            };
            panel.Controls.Add(hint);
            return panel;
        }

        // ---------------- Behaviour (unchanged logic) ----------------

        private void OnSaveKey(object sender, EventArgs e)
        {
            CaptureBoxes();
            WriteEnv("SWAI_PROVIDER", _shownProvider);
            WriteEnv("GEMINI_API_KEY", _geminiKey);
            WriteEnv("SWAI_GEMINI_MODEL", _geminiModel);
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
            if (_shownProvider == "openai")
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
        }

        /// <summary>Fill the boxes from the selected provider's fields.</summary>
        private void ApplyProviderToBoxes()
        {
            bool openAi = _providerBox.SelectedIndex == 1;
            _shownProvider = openAi ? "openai" : "gemini";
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
            if (_shownProvider == "openai")
                SetStatus(_openAiBase.Length == 0
                    ? "OpenAI-compatible: set a Base URL (Ollama: http://localhost:11434/v1)."
                    : "Ready - OpenAI-compatible (" + _openAiBase + ").");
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
            bool openAi = _shownProvider == "openai";
            if (!openAi && _geminiKey.Length == 0)
            {
                AppendLine("Set your Gemini API key first (top of this pane), then press Save.", Destructive, false);
                return;
            }
            if (openAi && _openAiModel.Length == 0)
            {
                AppendLine("Type the model name first (OpenAI-compatible mode). Examples: llama3.1 or qwen2.5-coder for Ollama; the provider's model slug for OpenRouter/Groq/DeepSeek.", Destructive, false);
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
            _busy = true;
            _sendBtn.Enabled = false;
            _sendBtn.Text = "Sending...";
            SetStatus("Thinking...");
            try
            {
                string reply = openAi ? await _openAiClient.SendAsync(text)
                                      : await _geminiClient.SendAsync(text);
                AppendLine("AI: " + reply, Color.Black, false);
                SetStatus("Ready.");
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
                _sendBtn.Text = "Send";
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
            bool openAi = _shownProvider == "openai";
            if (!openAi && _geminiKey.Length == 0)
            {
                AppendLine("Set your Gemini API key first (top of this pane), then press Save.", Destructive, false);
                return;
            }
            if (openAi && _openAiModel.Length == 0)
            {
                AppendLine("Type the model name first (OpenAI-compatible mode).", Destructive, false);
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
                string context = Planner.BuildContext(ExecuteTool);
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
                _planBtn.Enabled = true;
            }
        }

        private void EnsureActiveClient()
        {
            if (_shownProvider == "openai")
            {
                string sig = _openAiKey + "|" + _openAiBase + "|" + _openAiModel + "|" + _openAiApi;
                if (_openAiClient != null && _openAiBuiltFor == sig) return;
                _openAiBuiltFor = sig;
                _openAiClient = new OpenAiChatClient(_openAiKey, _openAiBase, _openAiModel, _openAiApi, ExecuteTool,
                    trace => AppendLine("  " + trace, MutedText, false));
            }
            else
            {
                string sig = _geminiKey + "|" + _geminiModel;
                if (_geminiClient != null && _geminiBuiltFor == sig) return;
                _geminiBuiltFor = sig;
                _geminiClient = new GeminiChatClient(_geminiKey, _geminiModel, ExecuteTool,
                    trace => AppendLine("  " + trace, MutedText, false));
            }
        }

        /// <summary>Run one bridge action on the SW main thread; return its result dict.</summary>
        private Dictionary<string, object> ExecuteTool(string action, Dictionary<string, object> args)
        {
            Func<object> work = () => _commands.Execute(action, args ?? new Dictionary<string, object>());
            object result = (_dispatcher != null && _dispatcher.Available) ? _dispatcher.Invoke(work) : work();
            return result as Dictionary<string, object>
                   ?? new Dictionary<string, object> { { "ok", false }, { "error", "Unexpected result type." } };
        }

        private void AppendLine(string text, Color color, bool bold)
        {
            if (_history == null) return;
            text = StripMarkdown(text);
            bool rtl = IsRtlDominant(text);
            _history.SelectionStart = _history.TextLength;
            _history.SelectionLength = 0;
            _history.SelectionColor = color;
            _history.SelectionFont = new Font(_history.Font, bold ? FontStyle.Bold : FontStyle.Regular);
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
