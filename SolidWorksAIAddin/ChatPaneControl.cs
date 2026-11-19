using System;
using Environment = System.Environment; // alias: SolidWorks.Interop.sldworks also has an "Environment" type (CS0104)
using System.Collections.Generic;
using System.Drawing;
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
    /// Visual design (2026-11-20): styled to sit natively inside SolidWorks -
    /// Segoe UI throughout, the pane's light-gray background, PropertyManager-
    /// style group headers (pale blue bar, dark-blue bold text), flat buttons
    /// with the standard #ABADB3 border and light-blue hover, a SolidWorks-blue
    /// title band with an accent strip, a status dot like SolidWorks' own
    /// status indicators, and the blue primary Send button.
    /// </summary>
    public class ChatPaneControl : UserControl
    {
        // SolidWorks-flavoured palette
        private static readonly Color PaneBack = Color.FromArgb(240, 240, 240);
        private static readonly Color TitleBack = Color.FromArgb(232, 237, 243);
        private static readonly Color TitleText = Color.FromArgb(20, 50, 79);
        private static readonly Color GroupBack = Color.FromArgb(214, 222, 232);
        private static readonly Color GroupText = Color.FromArgb(31, 56, 100);
        private static readonly Color Accent = Color.FromArgb(0, 94, 184);       // SolidWorks blue
        private static readonly Color AccentHover = Color.FromArgb(27, 116, 201);
        private static readonly Color AccentBorder = Color.FromArgb(0, 75, 141);
        private static readonly Color BtnBack = Color.FromArgb(245, 245, 245);
        private static readonly Color BtnHover = Color.FromArgb(214, 232, 247);
        private static readonly Color BtnBorder = Color.FromArgb(171, 173, 179);
        private static readonly Color UserBlue = Color.FromArgb(0, 90, 158);

        private static readonly Font UiFont = new Font("Segoe UI", 9f);
        private static readonly Font BoldFont = new Font("Segoe UI", 9f, FontStyle.Bold);
        private static readonly Font GroupFont = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        private static readonly Font TitleFont = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        private static readonly Font ChatFont = new Font("Segoe UI", 9.5f);
        private static readonly Font HintFont = new Font("Segoe UI", 7.5f);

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

        private ComboBox _providerBox;
        private TextBox _keyBox;
        private Label _baseUrlLabel;
        private TextBox _baseUrlBox;
        private Label _apiLabel;
        private ComboBox _apiBox;
        private TextBox _modelBox;
        private Label _status;
        private Label _statusDot;
        private RichTextBox _history;
        private TextBox _input;
        private Button _sendBtn;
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

            AppendLine("SolidWorks AI Chat", TitleText, true);
            AppendLine("Type a request and press Send (Enter). Example: \"Build a plate 100x80x8 mm, then report its volume.\"",
                Color.Gray, false);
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

            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = PaneBack,
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 210));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 68));
            Controls.Add(root);

            root.Controls.Add(BuildTopSection(), 0, 0);
            root.Controls.Add(BuildChatSection(), 0, 1);
            root.Controls.Add(BuildInputSection(), 0, 2);
        }

        private Panel BuildTopSection()
        {
            var top = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };

            // Rows area first (Dock Fill), then the docked-top bars stack above it.
            var rows = new Panel { Dock = DockStyle.Fill, BackColor = PaneBack };
            var providerLabel = new Label { Text = "Provider:", Location = new Point(6, 9), Size = new Size(54, 16) };
            _providerBox = new ComboBox
            {
                Location = new Point(62, 6),
                Size = new Size(170, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = UiFont,
            };
            _providerBox.Items.AddRange(new object[] { "Gemini", "OpenAI-compatible" });
            // No SelectedIndex here and no event hookup: Initialize attaches
            // the handler and picks the saved provider (avoids the handler
            // firing mid-construction, before the other boxes exist).
            _saveBtn = FlatButton("Save", false);
            _saveBtn.Size = new Size(52, 23);
            _saveBtn.Click += OnSaveKey;
            var keyLabel = new Label { Text = "API Key:", Location = new Point(6, 35), Size = new Size(54, 16) };
            _keyBox = new TextBox
            {
                Location = new Point(62, 32),
                Size = new Size(140, 21),
                UseSystemPasswordChar = true,
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            _baseUrlLabel = new Label { Text = "Base URL:", Location = new Point(6, 61), Size = new Size(54, 16), Visible = false };
            _baseUrlBox = new TextBox
            {
                Location = new Point(62, 58),
                Size = new Size(170, 21),
                Text = "http://localhost:11434/v1",
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
                Visible = false,
            };
            _apiLabel = new Label { Text = "API:", Location = new Point(6, 87), Size = new Size(54, 16), Visible = false };
            _apiBox = new ComboBox
            {
                Location = new Point(62, 84),
                Size = new Size(170, 21),
                DropDownStyle = ComboBoxStyle.DropDownList,
                Font = UiFont,
                Visible = false,
            };
            _apiBox.Items.AddRange(new object[] { "Chat Completions", "Responses" });
            _apiBox.SelectedIndex = 0;
            var modelLabel = new Label { Text = "Model:", Location = new Point(6, 113), Size = new Size(54, 16) };
            _modelBox = new TextBox
            {
                Location = new Point(62, 110),
                Size = new Size(170, 21),
                Text = "gemini-2.5-flash",
                BorderStyle = BorderStyle.FixedSingle,
                Font = UiFont,
            };
            _statusDot = new Label
            {
                Text = "\u25CF", // filled circle
                Location = new Point(6, 136),
                Size = new Size(14, 14),
                ForeColor = Color.Gray,
                Font = UiFont,
            };
            _status = new Label
            {
                Location = new Point(22, 137),
                Size = new Size(300, 14),
                ForeColor = Color.FromArgb(68, 68, 68),
                Font = UiFont,
            };
            rows.Controls.AddRange(new Control[]
                { providerLabel, _providerBox, _saveBtn, keyLabel, _keyBox,
                  _baseUrlLabel, _baseUrlBox, _apiLabel, _apiBox,
                  modelLabel, _modelBox, _statusDot, _status });
            rows.Resize += (s, e) =>
            {
                int w = rows.ClientSize.Width;
                if (w < 200) return;
                _saveBtn.Location = new Point(w - 58, 5);
                _providerBox.Width = Math.Max(60, w - 62 - 64);
                _keyBox.Width = Math.Max(60, w - 62 - 6);
                _baseUrlBox.Width = Math.Max(60, w - 62 - 6);
                _apiBox.Width = Math.Max(60, w - 62 - 6);
                _modelBox.Width = Math.Max(60, w - 62 - 6);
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
                Location = new Point(34, 5),
                Size = new Size(190, 18),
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
            return top;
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
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0),
                Padding = new Padding(4, 4, 4, 0),
                BackColor = PaneBack,
            };
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            inputRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 76));
            _input = new TextBox
            {
                Multiline = true,
                Dock = DockStyle.Fill,
                Font = ChatFont,
                BorderStyle = BorderStyle.FixedSingle,
            };
            _input.KeyDown += OnInputKeyDown;
            _sendBtn = FlatButton("Send", true);
            _sendBtn.Dock = DockStyle.Fill;
            _sendBtn.Margin = new Padding(4, 0, 0, 0);
            _sendBtn.Click += async (s, e) => await SendCurrentAsync();
            inputRow.Controls.Add(_input, 0, 0);
            inputRow.Controls.Add(_sendBtn, 1, 0);
            panel.Controls.Add(inputRow);
            var hint = new Label
            {
                Text = "Enter to send  ·  Shift+Enter for a new line",
                Location = new Point(6, 50),
                Size = new Size(280, 14),
                ForeColor = Color.Gray,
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
                AppendLine("Set your Gemini API key first (top of this pane), then press Save.", Color.Red, false);
                return;
            }
            if (openAi && _openAiModel.Length == 0)
            {
                AppendLine("Type the model name first (OpenAI-compatible mode). Examples: llama3.1 or qwen2.5-coder for Ollama; the provider's model slug for OpenRouter/Groq/DeepSeek.", Color.Red, false);
                return;
            }
            if (_commands == null)
            {
                AppendLine("Pane is not connected to SolidWorks yet.", Color.Red, false);
                return;
            }

            EnsureActiveClient();
            AppendLine("You: " + text, UserBlue, false);
            _input.Clear();
            _busy = true;
            _sendBtn.Enabled = false;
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
                AppendLine("Error: " + ex.Message, Color.Red, false);
                SetStatus("Error - see above.");
            }
            finally
            {
                _busy = false;
                _sendBtn.Enabled = true;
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
                    trace => AppendLine("  " + trace, Color.Gray, false));
            }
            else
            {
                string sig = _geminiKey + "|" + _geminiModel;
                if (_geminiClient != null && _geminiBuiltFor == sig) return;
                _geminiBuiltFor = sig;
                _geminiClient = new GeminiChatClient(_geminiKey, _geminiModel, ExecuteTool,
                    trace => AppendLine("  " + trace, Color.Gray, false));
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
            _history.SelectionStart = _history.TextLength;
            _history.SelectionLength = 0;
            _history.SelectionColor = color;
            _history.SelectionFont = new Font(_history.Font, bold ? FontStyle.Bold : FontStyle.Regular);
            _history.AppendText(text + "\r\n");
            _history.SelectionStart = _history.TextLength;
            _history.ScrollToCaret();
        }

        private void SetStatus(string text)
        {
            if (_status != null) _status.Text = text;
            if (_statusDot != null)
            {
                if (text.StartsWith("Ready")) _statusDot.ForeColor = Color.FromArgb(46, 170, 79);
                else if (text.StartsWith("Thinking")) _statusDot.ForeColor = Color.FromArgb(230, 150, 0);
                else if (text.StartsWith("Error")) _statusDot.ForeColor = Color.Red;
                else _statusDot.ForeColor = Color.Gray;
            }
        }
    }
}
