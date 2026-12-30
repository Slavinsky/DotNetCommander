using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace DotNetCommander
{
    /// <summary>Edits one persisted conversation; the adjacent panel only supplies an explicit RAG suggestion.</summary>
    internal sealed class FormAiChat : Form
    {
        private readonly ChatStore store;
        private readonly ChatEngine engine = new ChatEngine();
        private readonly Func<string> adjacentPhysicalPath;
        private readonly ToolTip pathTip = new ToolTip();
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly ComboBox models;
        private readonly CheckBox ragEnabled;
        private readonly CheckBox autoTitle;
        private readonly Label ragPath;
        private readonly Label status;
        private readonly Label offerLabel;
        private readonly FlowLayoutPanel offerPanel;
        private readonly Button switchButton;
        private readonly Button sendButton;
        private readonly Button stopButton;
        private readonly Button newButton;
        private readonly Button refreshButton;
        private readonly Button changeSourceButton;
        private readonly Button saveCopyButton;
        private readonly TextBox prompt;
        private readonly ChatMarkdownView transcript;
        private readonly TextBox sources;
        private readonly ProgressBar progress;
        private readonly System.Windows.Forms.Timer transcriptTimer;
        private CancellationTokenSource generation;
        private ChatConversation conversation;
        private string relativePath;
        private string suggestedRoot;
        private string lastAdjacent;
        private string partial = string.Empty;
        private List<ChatSource> partialSources = new List<ChatSource>();
        private bool busy;
        private bool initializing;
        private bool loadingModels;
        private bool checkingAdjacent;
        private bool updatingRag;
        private bool closeRequested;
        private bool dirty;
        private bool historyTruncated;
        private bool transcriptPending;
        private bool loaded;
        private static readonly string GeometryPath = Path.Combine(System.Windows.Forms.Application.UserAppDataPath, "ai-chat-window.json");

        public FormAiChat(ChatStore store, string relativeConversationPath, Func<string> adjacentPhysicalPath = null, string newConversationFolder = "")
        {
            this.store = store ?? throw new ArgumentNullException(nameof(store));
            this.adjacentPhysicalPath = adjacentPhysicalPath;
            conversation = string.IsNullOrEmpty(relativeConversationPath)
                ? new ChatConversation { Title = L("chatNewTitle", "New conversation") }
                : store.Load(relativeConversationPath);
            relativePath = string.IsNullOrEmpty(relativeConversationPath)
                ? Path.Combine(newConversationFolder ?? string.Empty, conversation.Id + ".md")
                : relativeConversationPath;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterParent;
            Rectangle workingArea = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1060, 800);
            MinimumSize = new Size(Math.Min(640, workingArea.Width), Math.Min(480, workingArea.Height));
            Size = new Size(Math.Min(1060, workingArea.Width), Math.Min(800, workingArea.Height));
            AutoScaleMode = AutoScaleMode.Font;
            Icon = Properties.Resources.icon;

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(12), ColumnCount = 1, RowCount = 7 };
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 125));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 110));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true };
            toolbar.Controls.Add(new Label { Text = L("chatModel", "Model"), AutoSize = true, Margin = new Padding(0, 9, 8, 0) });
            models = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 270, Margin = new Padding(0, 4, 8, 4), AccessibleName = L("chatModel", "Model") };
            toolbar.Controls.Add(models);
            refreshButton = Button(L("chatRefreshModels", "Refresh models (F5)"), async () => await RefreshModelsAsync());
            newButton = Button(L("chatNew", "New conversation"), async () => await NewConversationAsync());
            toolbar.Controls.Add(refreshButton);
            toolbar.Controls.Add(newButton);
            autoTitle = new CheckBox { AutoSize = true, Margin = new Padding(0, 9, 8, 0), Text = L("chatAutoTitle", "Suggest title with model") };
            toolbar.Controls.Add(autoTitle);
            toolbar.Controls.Add(Button(L("chatCopy", "Copy last response"), CopyResponse));
            toolbar.Controls.Add(Button(L("chatSave", "Save"), () => SaveConversation()));
            saveCopyButton = Button(L("chatSaveCopy", "Save as copy"), SaveConversationCopy);
            toolbar.Controls.Add(saveCopyButton);
            toolbar.Controls.Add(Button(L("chatHelp", "Help (F1)"), ShowHelp));
            layout.Controls.Add(toolbar, 0, 0);

            var ragRow = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3 };
            ragRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ragRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            ragRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            ragEnabled = new CheckBox { AutoSize = true, Text = L("chatRagEnabled", "Use indexed files"), Margin = new Padding(0, 8, 8, 0) };
            ragPath = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, MinimumSize = new Size(100, 32) };
            changeSourceButton = Button(L("chatRagChange", "Change source…"), async () => await ChangeSourceAsync());
            ragRow.Controls.Add(ragEnabled, 0, 0);
            ragRow.Controls.Add(ragPath, 1, 0);
            ragRow.Controls.Add(changeSourceButton, 2, 0);
            ragEnabled.CheckedChanged += (_, __) => { if (updatingRag) return; conversation.RagEnabled = ragEnabled.Checked; dirty = true; SaveConversation(); UpdateRagDisplay(); };
            layout.Controls.Add(ragRow, 0, 1);
            offerPanel = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, Visible = false, WrapContents = true };
            offerLabel = new Label { AutoSize = true, Margin = new Padding(0, 8, 8, 0), MaximumSize = new Size(650, 0) };
            switchButton = Button(L("chatRagSwitch", "Use this source"), () => SetRagSource(suggestedRoot));
            offerPanel.Controls.Add(offerLabel);
            offerPanel.Controls.Add(switchButton);
            layout.Controls.Add(offerPanel, 0, 2);

            transcript = new ChatMarkdownView { AccessibleName = L("chatTranscript", "Conversation") };
            layout.Controls.Add(transcript, 0, 3);
            var sourceGroup = new GroupBox { Text = L("chatSources", "Sources for the last response"), Dock = DockStyle.Fill, Padding = new Padding(8) };
            sources = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Both, WordWrap = false, AccessibleName = sourceGroup.Text };
            sourceGroup.Controls.Add(sources);
            layout.Controls.Add(sourceGroup, 0, 4);

            var composer = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, Padding = new Padding(0, 6, 0, 0) };
            composer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            composer.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            prompt = new TextBox { Dock = DockStyle.Fill, Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, AccessibleName = L("chatPrompt", "Message (Ctrl+Enter to send)"), PlaceholderText = L("chatPrompt", "Message (Ctrl+Enter to send)") };
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = new Padding(8, 0, 0, 0) };
            sendButton = Button(L("chatSend", "Send"), async () => await SendAsync());
            stopButton = Button(L("chatStop", "Stop"), () => generation?.Cancel());
            actions.Controls.Add(sendButton);
            actions.Controls.Add(stopButton);
            composer.Controls.Add(prompt, 0, 0);
            composer.Controls.Add(actions, 1, 0);
            layout.Controls.Add(composer, 0, 5);
            var footer = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, Padding = new Padding(0, 6, 0, 0) };
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            footer.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 110));
            status = new Label { Dock = DockStyle.Fill, AutoSize = true, MaximumSize = new Size(850, 0) };
            progress = new ProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Visible = false, Height = 16 };
            footer.Controls.Add(status, 0, 0);
            footer.Controls.Add(progress, 1, 0);
            layout.Controls.Add(footer, 0, 6);
            Controls.Add(layout);
            DialogStyleService.ApplyDialogFont(this);
            transcriptTimer = new System.Windows.Forms.Timer { Interval = 150 };
            transcriptTimer.Tick += (_, __) => { if (Alive && transcriptPending) { transcriptPending = false; RefreshTranscript(); } };
            transcriptTimer.Start();
            RestoreGeometry();
            UpdateRagDisplay();
            RefreshTranscript();
            SetBusy(false);
            Shown += async (_, __) => { loaded = true; await InitializeAsync(); if (!IsDisposed) prompt.Focus(); };
            Activated += async (_, __) => { if (loaded && !initializing && !busy) await CheckAdjacentAsync(false); };
            FormClosing += OnClosing;
        }

        public event EventHandler ConversationChanged;
        public string CurrentConversationPath => relativePath;
        private bool Alive => !IsDisposed && !Disposing && !lifetime.IsCancellationRequested;
        private static string L(string key, string fallback) { string value = Language.getString(key); return string.IsNullOrWhiteSpace(value) || value == key ? fallback : value; }
        private static Button Button(string text, Action action) { var button = new Button { Text = text, AutoSize = true, MinimumSize = new Size(105, 32), Margin = new Padding(0, 2, 6, 2) }; button.Click += (_, __) => action(); return button; }

        private async Task InitializeAsync()
        {
            initializing = true;
            SetBusy(false);
            try
            {
                if (!string.IsNullOrEmpty(conversation.RagRoot))
                {
                    string eligible = await engine.ResolveRagRootAsync(conversation.RagRoot, lifetime.Token);
                    if (!Alive) return;
                    if (string.IsNullOrEmpty(eligible)) status.Text = L("chatRagUnavailable", "The saved index is unavailable. You can continue as a normal chat.");
                }
                await CheckAdjacentAsync(conversation.Messages.Count == 0 && string.IsNullOrEmpty(conversation.RagRoot) && conversation.RagEnabled);
                await RefreshModelsAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError("Initialize", ex); }
            finally { initializing = false; if (Alive) SetBusy(false); }
        }

        private async Task RefreshModelsAsync()
        {
            if (busy || loadingModels || !Alive) return;
            loadingModels = true;
            SetBusy(false);
            try
            {
                string previous = models.SelectedItem as string ?? conversation.Messages.LastOrDefault(m => m.Role == "assistant")?.Model ?? Properties.Settings.Default.AiOrganizerModel;
                var available = await engine.GetModelsAsync(lifetime.Token);
                if (!Alive) return;
                models.Items.Clear();
                foreach (var model in available) models.Items.Add(model.Name);
                if (models.Items.Contains(previous ?? string.Empty)) models.SelectedItem = previous;
                else if (models.Items.Count > 0) models.SelectedIndex = 0;
                if (!string.IsNullOrEmpty(previous) && !models.Items.Contains(previous)) status.Text = L("chatModelUnavailable", "The previous model is unavailable. Select an available model to continue.");
                else if (models.Items.Count == 0) status.Text = L("chatNoModels", "No chat models are available. Check Ollama and refresh models.");
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError("Models", ex); }
            finally { loadingModels = false; if (Alive) SetBusy(busy); }
        }

        private async Task CheckAdjacentAsync(bool autoConnect)
        {
            if (checkingAdjacent || !Alive) return;
            checkingAdjacent = true;
            try
            {
                string folder = adjacentPhysicalPath?.Invoke();
                if (string.Equals(folder, lastAdjacent, StringComparison.OrdinalIgnoreCase) && !autoConnect) return;
                lastAdjacent = folder;
                string eligible = await engine.ResolveRagRootAsync(folder, lifetime.Token);
                if (!Alive) return;
                suggestedRoot = eligible;
                if (autoConnect && !string.IsNullOrEmpty(eligible)) SetRagSource(eligible);
                else
                {
                    offerPanel.Visible = !string.IsNullOrEmpty(eligible) && !string.Equals(eligible, conversation.RagRoot, StringComparison.OrdinalIgnoreCase);
                    offerLabel.Text = L("chatRagOffer", "An indexed folder is available in the adjacent panel:") + " " + eligible;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError("AdjacentSource", ex); }
            finally { checkingAdjacent = false; }
        }

        private async Task ChangeSourceAsync()
        {
            if (busy || initializing) return;
            using var picker = new FolderBrowserDialog { Description = L("chatRagChoose", "Choose an indexed folder. Indexing will not start automatically."), UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (picker.ShowDialog(this) != DialogResult.OK) return;
            initializing = true;
            SetBusy(false);
            try
            {
                string eligible = await engine.ResolveRagRootAsync(picker.SelectedPath, lifetime.Token);
                if (!Alive) return;
                if (string.IsNullOrEmpty(eligible)) status.Text = L("chatRagMissing", "This folder has no available index. The current source has been kept.");
                else SetRagSource(eligible);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { ShowError("ChangeSource", ex); }
            finally { initializing = false; if (Alive) SetBusy(false); }
        }

        private void SetRagSource(string root)
        {
            conversation.RagRoot = root;
            conversation.RagEnabled = true;
            dirty = true;
            SaveConversation();
            offerPanel.Visible = false;
            UpdateRagDisplay();
        }

        private void UpdateRagDisplay()
        {
            updatingRag = true;
            ragEnabled.Checked = conversation.RagEnabled && !string.IsNullOrEmpty(conversation.RagRoot);
            ragEnabled.Enabled = !busy && !initializing && !string.IsNullOrEmpty(conversation.RagRoot);
            ragPath.Text = string.IsNullOrEmpty(conversation.RagRoot) ? L("chatRagNone", "No index connected — normal chat") : conversation.RagRoot;
            ragPath.AccessibleDescription = ragPath.Text;
            pathTip.SetToolTip(ragPath, ragPath.Text);
            updatingRag = false;
        }

        private async Task SendAsync()
        {
            if (busy || initializing || loadingModels || !Alive || models.SelectedItem == null || string.IsNullOrWhiteSpace(prompt.Text)) return;
            string model = (string)models.SelectedItem;
            string userText = prompt.Text.Trim();
            bool firstMessage = conversation.Revision == 0 && conversation.Messages.Count == 0;
            if (firstMessage) conversation.Title = ChatTitle.FromText(userText, L("chatNewTitle", "New conversation"));
            conversation.Messages.Add(new ChatMessage { Role = "user", Content = userText, Timestamp = DateTimeOffset.UtcNow });
            dirty = true;
            if (!SaveConversation()) { conversation.Messages.RemoveAt(conversation.Messages.Count - 1); return; }
            prompt.Clear();
            partial = string.Empty;
            partialSources.Clear();
            historyTruncated = false;
            bool generationWarning = false;
            string firstAnswer = null;
            generation = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            SetBusy(true);
            RefreshTranscript();
            try
            {
                var updates = new Progress<ChatStreamUpdate>(update =>
                {
                    if (!Alive || !busy) return;
                    partial += update.Delta ?? string.Empty;
                    if (update.Sources != null) partialSources = update.Sources.ToList();
                    historyTruncated |= update.HistoryTruncated;
                    if (!string.IsNullOrEmpty(update.Error)) { generationWarning = true; status.Text = L("chatRagWarning", "RAG is unavailable; continuing as normal chat.") + " " + update.Error; }
                    else if (update.RagState == ChatRagState.NoMatches) { generationWarning = true; status.Text = L("chatNoMatches", "No relevant indexed fragments were found; answering without file context."); }
                    if (historyTruncated) status.Text = L("chatContextLimited", "Only the recent conversation fits the model context. The full history remains saved.");
                    transcriptPending = true;
                });
                ChatMessage answer = await engine.StreamAsync(conversation, model, updates, generation.Token);
                conversation.Messages.Add(answer);
                if (firstMessage && autoTitle.Checked) firstAnswer = answer.Content;
                partial = string.Empty;
                dirty = true;
                if (Alive && !historyTruncated && !generationWarning) status.Text = L("chatReady", "Ready");
            }
            catch (OperationCanceledException)
            {
                PreservePartial(model);
                if (Alive) status.Text = L("chatStopped", "Generation stopped. Any partial response has been saved.");
            }
            catch (Exception ex) { PreservePartial(model); ShowError("Send", ex); }
            finally
            {
                generation.Dispose();
                generation = null;
                bool saved = SaveConversation();
                if (Alive)
                {
                    SetBusy(false);
                    RefreshTranscript();
                    if (saved && !closeRequested && firstAnswer != null)
                        _ = SuggestTitleAsync(conversation, relativePath, model, userText, firstAnswer);
                    prompt.Focus();
                    if (closeRequested && saved) Close();
                }
            }
        }

        private void PreservePartial(string model)
        {
            if (partial.Length == 0) return;
            conversation.Messages.Add(new ChatMessage { Role = "assistant", Model = model, Content = partial, Timestamp = DateTimeOffset.UtcNow, Sources = partialSources });
            partial = string.Empty;
            dirty = true;
        }

        private bool SaveConversation()
        {
            if (!dirty || (conversation.Revision == 0 && conversation.Messages.Count == 0)) return true;
            try { store.Save(relativePath, conversation); dirty = false; ConversationChanged?.Invoke(this, EventArgs.Empty); return true; }
            catch (Exception ex) { closeRequested = false; ShowError("Save", ex); return false; }
        }

        private void SaveConversationCopy()
        {
            if (busy || initializing || !Alive) return;
            try
            {
                ChatConversation copy = store.CreateConversation(Path.GetDirectoryName(relativePath) ?? string.Empty, conversation.Title);
                string copyPath = store.GetConversationPath(copy);
                copy.RagRoot = conversation.RagRoot;
                copy.RagEnabled = conversation.RagEnabled;
                copy.Messages = conversation.Messages.ToList();
                // Keep the original in-memory conversation until the complete copy is durable.
                store.Save(copyPath, copy);
                conversation = copy;
                relativePath = copyPath;
                dirty = false;
                closeRequested = false;
                status.Text = L("chatReady", "Ready");
                RefreshTranscript();
                ConversationChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex) { ShowError("SaveCopy", ex); }
        }

        private async Task NewConversationAsync()
        {
            if (busy || initializing || !SaveConversation()) return;
            try
            {
                string folder = Path.GetDirectoryName(relativePath) ?? string.Empty;
                conversation = new ChatConversation { Title = L("chatNewTitle", "New conversation") };
                relativePath = Path.Combine(folder, conversation.Id + ".md");
                dirty = false;
                partial = string.Empty;
                prompt.Clear();
                lastAdjacent = null;
                ConversationChanged?.Invoke(this, EventArgs.Empty);
                UpdateRagDisplay();
                RefreshTranscript();
                await InitializeAsync();
            }
            catch (Exception ex) { ShowError("New", ex); }
        }

        private async Task SuggestTitleAsync(ChatConversation original, string path, string model, string firstUser, string firstAnswer)
        {
            string initialTitle = original.Title;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                timeout.CancelAfter(TimeSpan.FromSeconds(10));
                var isolated = new ChatConversation { RagEnabled = false };
                string user = firstUser.Length > 4000 ? firstUser.Substring(0, 4000) : firstUser;
                string answer = firstAnswer.Length > 4000 ? firstAnswer.Substring(0, 4000) : firstAnswer;
                isolated.Messages.Add(new ChatMessage { Role = "user", Content = "Suggest only a short title of at most five words for this exchange, in the user's language.\nUser: " + user + "\nAssistant: " + answer });
                ChatMessage result = await engine.StreamAsync(isolated, model, null, timeout.Token);
                if (!Alive || !ReferenceEquals(original, conversation) || busy || dirty || original.Revision == 0 || original.Title != initialTitle) return;
                ChatConversation disk = store.Load(path);
                if (disk.Revision != original.Revision || disk.Title != initialTitle) return;
                string title = ChatTitle.FromText(result.Content.Trim().Trim('"', '\''), string.Empty);
                if (string.IsNullOrEmpty(title) || title == initialTitle) return;
                original.Title = title;
                try { store.Save(path, original); }
                catch { original.Title = initialTitle; throw; }
                RefreshTranscript();
                ConversationChanged?.Invoke(this, EventArgs.Empty);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LogService.LogException("FormAiChat.SuggestTitle", ex); }
        }

        private void RefreshTranscript()
        {
            Text = conversation.Title + " — " + L("chatWindowTitle", "AI Chat");
            var text = new StringBuilder();
            foreach (var message in conversation.Messages)
            {
                string role = message.Role == "assistant" ? L("chatAssistant", "Assistant") : L("chatUser", "You");
                text.Append("## ").Append(role);
                if (!string.IsNullOrEmpty(message.Model)) text.Append(" · ").Append(message.Model);
                text.Append(" · ").Append(message.Timestamp.ToLocalTime().ToString("g")).Append("\n\n").Append(message.Content).Append("\n\n");
                AppendCitations(text, message.Sources);
            }
            if (busy) text.Append("## ").Append(L("chatAssistant", "Assistant")).Append("\n\n").Append(partial);
            if (text.Length == 0) text.Append(L("chatEmpty", "Start a conversation by writing a message below."));
            transcript.SetMarkdown(text.ToString());
            var lastSources = busy ? partialSources : conversation.Messages.LastOrDefault(m => m.Role == "assistant")?.Sources;
            sources.Text = lastSources == null || lastSources.Count == 0 ? L("chatNoSources", "No file sources used.") : string.Join(Environment.NewLine + Environment.NewLine, lastSources.Select((s, i) => $"[{i + 1}] {s.FilePath} — {L("chatChunk", "chunk")} {s.ChunkIndex}, {s.Score:0.000}{Environment.NewLine}{s.Text}"));
        }

        private static void AppendCitations(StringBuilder text, IReadOnlyList<ChatSource> citations)
        {
            if (citations == null || citations.Count == 0) return;
            text.Append(L("chatSources", "Sources for the last response")).Append(":\n\n");
            for (int i = 0; i < citations.Count; i++) text.Append('[').Append(i + 1).Append("] ").Append(citations[i].FilePath.Replace("\n", " ").Replace("\r", " ")).Append(" · ").Append(L("chatChunk", "chunk")).Append(' ').Append(citations[i].ChunkIndex).Append("\n\n");
        }

        private void CopyResponse()
        {
            string content = busy ? partial : conversation.Messages.LastOrDefault(m => m.Role == "assistant")?.Content;
            if (string.IsNullOrEmpty(content)) return;
            try { Clipboard.SetText(content); }
            catch (Exception ex) { ShowError("Copy", ex); }
        }

        private void SetBusy(bool value)
        {
            busy = value;
            sendButton.Enabled = !value && !initializing && !loadingModels && models.Items.Count > 0;
            stopButton.Enabled = value;
            prompt.Enabled = !value;
            models.Enabled = !value && !loadingModels;
            newButton.Enabled = !value && !initializing;
            saveCopyButton.Enabled = !value && !initializing;
            refreshButton.Enabled = !value && !loadingModels;
            changeSourceButton.Enabled = !value && !initializing;
            switchButton.Enabled = !value && !initializing;
            progress.Visible = value;
            if (value) status.Text = L("chatGenerating", "Generating…");
            UpdateRagDisplay();
        }

        private void ShowError(string operation, Exception ex)
        {
            LogService.LogException("FormAiChat." + operation, ex);
            if (!Alive) return;
            status.Text = L("chatError", "The operation failed. Check the server, selected model or storage and try again.") + " " + ex.Message;
        }

        private void ShowHelp()
        {
            using var help = new FormKeyboardHelp(L("chatWindowTitle", "AI Chat"), L("chatPrompt", "Message (Ctrl+Enter to send)"), new[] {
                new KeyboardHelpItem("Ctrl+Enter", L("chatSend", "Send")),
                new KeyboardHelpItem("F5 / Ctrl+R", L("chatRefreshModels", "Refresh models (F5)")),
                new KeyboardHelpItem("Ctrl+N", L("chatNew", "New conversation")),
                new KeyboardHelpItem("Alt+S", L("chatStop", "Stop")),
                new KeyboardHelpItem("Esc", L("chatCloseHelp", "Close the window and cancel generation")) });
            help.ShowDialog(this);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            if (keyData == Keys.F1) { ShowHelp(); return true; }
            if (keyData == (Keys.Control | Keys.Enter)) { _ = SendAsync(); return true; }
            if (keyData == Keys.F5 || keyData == (Keys.Control | Keys.R)) { _ = RefreshModelsAsync(); return true; }
            if (keyData == (Keys.Control | Keys.N)) { _ = NewConversationAsync(); return true; }
            if (keyData == (Keys.Alt | Keys.S)) { generation?.Cancel(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        private void OnClosing(object sender, FormClosingEventArgs e)
        {
            if (busy) { closeRequested = true; generation?.Cancel(); e.Cancel = true; return; }
            if (!SaveConversation()) { e.Cancel = true; return; }
            SaveGeometry();
            lifetime.Cancel();
        }

        private void RestoreGeometry()
        {
            try
            {
                if (!File.Exists(GeometryPath)) return;
                int[] bounds = JsonSerializer.Deserialize<int[]>(File.ReadAllText(GeometryPath));
                if (bounds?.Length != 4 || bounds[2] < MinimumSize.Width || bounds[3] < MinimumSize.Height) return;
                var rectangle = new Rectangle(bounds[0], bounds[1], bounds[2], bounds[3]);
                Screen screen = Screen.AllScreens.FirstOrDefault(candidate => candidate.WorkingArea.IntersectsWith(rectangle));
                if (screen == null) return;
                Rectangle area = screen.WorkingArea;
                int width = Math.Min(rectangle.Width, area.Width);
                int height = Math.Min(rectangle.Height, area.Height);
                StartPosition = FormStartPosition.Manual;
                Bounds = new Rectangle(
                    Math.Clamp(rectangle.Left, area.Left, area.Right - width),
                    Math.Clamp(rectangle.Top, area.Top, area.Bottom - height),
                    width,
                    height);
            }
            catch (Exception ex) { LogService.LogException("FormAiChat.RestoreGeometry", ex); }
        }

        private void SaveGeometry()
        {
            if (WindowState != FormWindowState.Normal) return;
            try { Directory.CreateDirectory(Path.GetDirectoryName(GeometryPath)); File.WriteAllText(GeometryPath, JsonSerializer.Serialize(new[] { Left, Top, Width, Height })); }
            catch (Exception ex) { LogService.LogException("FormAiChat.SaveGeometry", ex); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { transcriptTimer.Dispose(); pathTip.Dispose(); lifetime.Cancel(); generation?.Cancel(); engine.Dispose(); lifetime.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
