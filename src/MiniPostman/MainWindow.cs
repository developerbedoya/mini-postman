using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Gtk;

namespace MiniPostman
{
    /// <summary>
    /// Serializable state for a request tab (for collections).
    /// </summary>
    public class RequestState
    {
        public string? Title { get; set; }
        public string? Method { get; set; }
        public string? Url { get; set; }
        public string? Headers { get; set; }
        public string? Body { get; set; }
    }

    /// <summary>
    /// One "Postman request" tab (method, URL, headers, body, response).
    /// </summary>
    public class RequestTab : VBox
    {
        private static readonly string[] HttpMethods = { "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD" };

        private readonly ComboBoxText _methodCombo;
        private readonly Entry _urlEntry;
        private readonly Button _sendButton;

        private readonly TextView _requestHeadersView;
        private readonly TextView _requestBodyView;

        private readonly Label _statusLabel;
        private readonly TextView _responseHeadersView;
        private readonly TextView _responseBodyView;

        private readonly Button _prettyJsonButton;

        private string _currentTitle = "Request";

        // Shared HttpClient for all tabs
        private static readonly HttpClient HttpClient = new HttpClient();

        // Expose a simple title-changed event
        public event Action<string>? TitleChanged;

        public RequestTab() : base(false, 6)
        {
            // === TOP BAR: METHOD + URL + SEND ===
            var topBox = new HBox(false, 6);

            _methodCombo = new ComboBoxText();
            foreach (var m in HttpMethods)
            {
                _methodCombo.AppendText(m);
            }
            _methodCombo.Active = 0;

            _urlEntry = new Entry
            {
                PlaceholderText = "https://example.com/api"
            };

            _sendButton = new Button("Send");
            _sendButton.Clicked += OnSendClicked;

            // When method or URL changes, update the tab title
            _methodCombo.Changed += OnMethodOrUrlChanged;
            _urlEntry.Changed += OnMethodOrUrlChanged;

            topBox.PackStart(_methodCombo, false, false, 0);
            topBox.PackStart(_urlEntry, true, true, 0);
            topBox.PackStart(_sendButton, false, false, 0);

            PackStart(topBox, false, false, 0);

            // === INNER NOTEBOOK: REQUEST / RESPONSE ===
            var notebook = new Notebook();

            // ----- REQUEST PAGE -----
            var requestBox = new VBox(false, 6);

            requestBox.PackStart(
                new Label("Headers (one per line: Name: Value; use # for comments)"),
                false, false, 0);

            _requestHeadersView = new TextView { Monospace = true };
            var headersScroll = new ScrolledWindow();
            headersScroll.Add(_requestHeadersView);
            requestBox.PackStart(headersScroll, true, true, 0);

            requestBox.PackStart(new Label("Body"), false, false, 0);

            _requestBodyView = new TextView { Monospace = true };
            var bodyScroll = new ScrolledWindow();
            bodyScroll.Add(_requestBodyView);
            requestBox.PackStart(bodyScroll, true, true, 0);

            notebook.AppendPage(requestBox, new Label("Request"));

            // ----- RESPONSE PAGE -----
            var responseBox = new VBox(false, 6);

            _statusLabel = new Label("Status: -");
            responseBox.PackStart(_statusLabel, false, false, 0);

            responseBox.PackStart(new Label("Response headers"), false, false, 0);

            _responseHeadersView = new TextView
            {
                Editable = false,
                Monospace = true
            };
            var respHeadersScroll = new ScrolledWindow();
            respHeadersScroll.Add(_responseHeadersView);
            responseBox.PackStart(respHeadersScroll, true, true, 0);

            // Response body label + toolbar
            responseBox.PackStart(new Label("Response body"), false, false, 0);

            var bodyToolbar = new HBox(false, 6);
            _prettyJsonButton = new Button("Pretty JSON");
            _prettyJsonButton.Clicked += OnPrettyJsonClicked;
            bodyToolbar.PackStart(_prettyJsonButton, false, false, 0);
            responseBox.PackStart(bodyToolbar, false, false, 0);

            _responseBodyView = new TextView
            {
                Editable = false,
                Monospace = true
            };
            var respBodyScroll = new ScrolledWindow();
            respBodyScroll.Add(_responseBodyView);
            responseBox.PackStart(respBodyScroll, true, true, 0);

            notebook.AppendPage(responseBox, new Label("Response"));

            PackStart(notebook, true, true, 0);

            // Initialize title for the very first time
            UpdateTitle();
        }

        // Called when method or URL changes
        private void OnMethodOrUrlChanged(object? sender, EventArgs e)
        {
            UpdateTitle();
        }

        private void UpdateTitle()
        {
            var method = _methodCombo.ActiveText ?? "GET";
            var url = _urlEntry.Text?.Trim() ?? string.Empty;

            string title;

            if (string.IsNullOrEmpty(url))
            {
                // No URL yet, show only method
                title = method;
            }
            else
            {
                // Try to extract the path: GET /users
                if (Uri.TryCreate(url, UriKind.Absolute, out var uri))
                {
                    var path = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : uri.AbsolutePath;
                    title = $"{method} {path}";
                }
                else
                {
                    // Not a full URL (maybe relative or invalid), shorten if needed
                    const int maxLen = 30;
                    var shortUrl = url.Length > maxLen ? url.Substring(0, maxLen) + "…" : url;
                    title = $"{method} {shortUrl}";
                }
            }

            _currentTitle = title;
            TitleChanged?.Invoke(title);
        }

        // === Pretty JSON button handler ===
        private void OnPrettyJsonClicked(object? sender, EventArgs e)
        {
            var text = _responseBodyView.Buffer.Text;

            if (string.IsNullOrWhiteSpace(text))
                return;

            try
            {
                using var doc = JsonDocument.Parse(text);
                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };

                // Serialize the root element back as indented JSON
                string pretty = JsonSerializer.Serialize(doc.RootElement, options);

                _responseBodyView.Buffer.Text = pretty;
            }
            catch (JsonException)
            {
                _statusLabel.Text = "Status: Not valid JSON to format";
            }
        }

        // === SEND BUTTON HANDLER (per tab) ===
        private async void OnSendClicked(object? sender, EventArgs e)
        {
            _sendButton.Sensitive = false;
            _statusLabel.Text = "Status: Sending...";
            _responseHeadersView.Buffer.Text = string.Empty;
            _responseBodyView.Buffer.Text = string.Empty;

            var methodName = _methodCombo.ActiveText ?? "GET";
            var method = new HttpMethod(methodName);

            var url = _urlEntry.Text?.Trim();
            if (string.IsNullOrWhiteSpace(url))
            {
                _statusLabel.Text = "Status: Please enter an URL";
                _sendButton.Sensitive = true;
                return;
            }

            var request = new HttpRequestMessage(method, url);

            // ---- Parse headers (Name: Value) ----
            var headersText = _requestHeadersView.Buffer.Text;
            var headers = new List<KeyValuePair<string, string>>();
            string? contentTypeHeader = null;

            using (var reader = new StringReader(headersText))
            {
                string? line;
                while ((line = reader.ReadLine()) != null)
                {
                    line = line.Trim();
                    if (string.IsNullOrEmpty(line) || line.StartsWith("#"))
                        continue;

                    var colonIndex = line.IndexOf(':');
                    if (colonIndex <= 0)
                        continue;

                    var name = line.Substring(0, colonIndex).Trim();
                    var value = line.Substring(colonIndex + 1).Trim();

                    if (name.Length == 0)
                        continue;

                    if (string.Equals(name, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    {
                        contentTypeHeader = value;
                    }

                    headers.Add(new KeyValuePair<string, string>(name, value));
                }
            }

            // ---- Body for methods that allow it ----
            var bodyText = _requestBodyView.Buffer.Text;
            var methodAllowsBody =
                method == HttpMethod.Post ||
                method == HttpMethod.Put ||
                string.Equals(method.Method, "PATCH", StringComparison.OrdinalIgnoreCase);

            if (!string.IsNullOrEmpty(bodyText) && methodAllowsBody)
            {
                var mediaType = contentTypeHeader ?? "application/json";
                request.Content = new StringContent(bodyText, Encoding.UTF8, mediaType);
            }

            // ---- Apply headers ----
            foreach (var h in headers)
            {
                if (string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase))
                    continue; // already used for StringContent

                if (!request.Headers.TryAddWithoutValidation(h.Key, h.Value))
                {
                    // If it's not a request header, maybe it's a content header
                    if (request.Content != null)
                    {
                        request.Content.Headers.TryAddWithoutValidation(h.Key, h.Value);
                    }
                }
            }

            try
            {
                var response = await HttpClient.SendAsync(request);

                var status = $"Status: {(int)response.StatusCode} {response.ReasonPhrase}";

                var headersLines = new List<string>();
                foreach (var h in response.Headers)
                {
                    headersLines.Add($"{h.Key}: {string.Join(", ", h.Value)}");
                }
                foreach (var h in response.Content.Headers)
                {
                    headersLines.Add($"{h.Key}: {string.Join(", ", h.Value)}");
                }

                var headersJoined = string.Join(Environment.NewLine, headersLines);

                var responseBody = await response.Content.ReadAsStringAsync();

                // Update UI from GTK main thread
                Application.Invoke(delegate
                {
                    _statusLabel.Text = status;
                    _responseHeadersView.Buffer.Text = headersJoined;
                    _responseBodyView.Buffer.Text = responseBody;
                });
            }
            catch (Exception ex)
            {
                Application.Invoke(delegate
                {
                    _statusLabel.Text = "Status: Error";
                    _responseBodyView.Buffer.Text = ex.ToString();
                });
            }
            finally
            {
                Application.Invoke(delegate { _sendButton.Sensitive = true; });
            }
        }

        // === State (for collections) ===
        public RequestState GetState()
        {
            return new RequestState
            {
                Title = _currentTitle,
                Method = _methodCombo.ActiveText ?? "GET",
                Url = _urlEntry.Text ?? string.Empty,
                Headers = _requestHeadersView.Buffer.Text ?? string.Empty,
                Body = _requestBodyView.Buffer.Text ?? string.Empty
            };
        }

        public void LoadState(RequestState state)
        {
            // Method
            var method = state.Method ?? "GET";
            
            var index = Array.FindIndex(
                HttpMethods,
                m => m.Equals(method, StringComparison.OrdinalIgnoreCase));

            _methodCombo.Active = index >= 0 ? index : 0;

            // URL, headers, body
            _urlEntry.Text = state.Url ?? string.Empty;
            _requestHeadersView.Buffer.Text = state.Headers ?? string.Empty;
            _requestBodyView.Buffer.Text = state.Body ?? string.Empty;

            // Update title (will also fire TitleChanged)
            UpdateTitle();
        }
    }

    /// <summary>
    /// Main window: manages a Notebook of RequestTab pages and collections.
    /// </summary>
    public class MainWindow : Window
    {
        private readonly Notebook _tabsNotebook;
        private int _tabCounter = 0;

        public MainWindow() : base("Mini Postman")
        {
            DefaultWidth = 900;
            DefaultHeight = 600;
            BorderWidth = 6;

            var mainBox = new VBox(false, 6);

            // === TOP TOOLBAR: New / Close / Save / Load ===
            var toolbarBox = new HBox(false, 6);

            var newTabButton = new Button("New Tab");
            newTabButton.Clicked += (s, e) => AddNewTab();

            var closeTabButton = new Button("Close Tab");
            closeTabButton.Clicked += (s, e) => CloseCurrentTab();

            var saveCollectionButton = new Button("Save Collection");
            saveCollectionButton.Clicked += (s, e) => SaveCollection();

            var loadCollectionButton = new Button("Load Collection");
            loadCollectionButton.Clicked += (s, e) => LoadCollection();

            toolbarBox.PackStart(newTabButton, false, false, 0);
            toolbarBox.PackStart(closeTabButton, false, false, 0);
            toolbarBox.PackStart(saveCollectionButton, false, false, 0);
            toolbarBox.PackStart(loadCollectionButton, false, false, 0);

            mainBox.PackStart(toolbarBox, false, false, 0);

            // === NOTEBOOK OF REQUEST TABS ===
            _tabsNotebook = new Notebook();
            mainBox.PackStart(_tabsNotebook, true, true, 0);

            Add(mainBox);

            // Start with a first tab
            AddNewTab();

            DeleteEvent += (o, args) => Application.Quit();
        }

        private void AddNewTab(RequestState? initialState = null)
        {
            var tab = new RequestTab();
            _tabCounter++;

            var tabLabel = new Label($"Request {_tabCounter}");

            // When the tab notifies a new title, update the label text
            tab.TitleChanged += title =>
            {
                Application.Invoke(delegate
                {
                    tabLabel.Text = title;
                });
            };

            _tabsNotebook.AppendPage(tab, tabLabel);
            tab.ShowAll();

            if (initialState != null)
            {
                tab.LoadState(initialState);
                // If the collection had a Title, override label once
                if (!string.IsNullOrWhiteSpace(initialState.Title))
                {
                    tabLabel.Text = initialState.Title;
                }
            }

            _tabsNotebook.CurrentPage = _tabsNotebook.NPages - 1;
        }

        private void CloseCurrentTab()
        {
            // Keep at least 1 tab open
            if (_tabsNotebook.NPages <= 1)
                return;

            var page = _tabsNotebook.CurrentPage;
            if (page >= 0)
            {
                var widget = _tabsNotebook.GetNthPage(page);
                _tabsNotebook.RemovePage(page);
                widget.Dispose();
            }
        }

        private void SaveCollection()
        {
            using var dialog = new FileChooserDialog(
                "Save Collection",
                this,
                FileChooserAction.Save,
                "Cancel", ResponseType.Cancel,
                "Save", ResponseType.Accept);

            dialog.DoOverwriteConfirmation = true;

            var filter = new FileFilter
            {
                Name = "JSON files"
            };
            filter.AddPattern("*.json");
            dialog.AddFilter(filter);

            if (dialog.Run() == (int)ResponseType.Accept)
            {
                var states = new List<RequestState>();

                for (int i = 0; i < _tabsNotebook.NPages; i++)
                {
                    if (_tabsNotebook.GetNthPage(i) is RequestTab tab)
                    {
                        states.Add(tab.GetState());
                    }
                }

                var options = new JsonSerializerOptions
                {
                    WriteIndented = true
                };

                try
                {
                    var json = JsonSerializer.Serialize(states, options);
                    File.WriteAllText(dialog.Filename, json, Encoding.UTF8);
                }
                catch (Exception ex)
                {
                    ShowError("Failed to save collection:\n" + ex.Message);
                }
            }

            dialog.Destroy();
        }

        private void LoadCollection()
        {
            using var dialog = new FileChooserDialog(
                "Load Collection",
                this,
                FileChooserAction.Open,
                "Cancel", ResponseType.Cancel,
                "Open", ResponseType.Accept);

            var filter = new FileFilter
            {
                Name = "JSON files"
            };
            filter.AddPattern("*.json");
            dialog.AddFilter(filter);

            if (dialog.Run() == (int)ResponseType.Accept)
            {
                try
                {
                    var json = File.ReadAllText(dialog.Filename, Encoding.UTF8);
                    var states = JsonSerializer.Deserialize<List<RequestState>>(json) ?? new List<RequestState>();

                    if (states.Count == 0)
                    {
                        ShowError("The collection is empty.");
                    }
                    else
                    {
                        // Clear current tabs
                        while (_tabsNotebook.NPages > 0)
                        {
                            var widget = _tabsNotebook.GetNthPage(0);
                            _tabsNotebook.RemovePage(0);
                            widget.Dispose();
                        }

                        // Reset counter so labels start clean again
                        _tabCounter = 0;

                        foreach (var state in states)
                        {
                            AddNewTab(state);
                        }
                    }
                }
                catch (Exception ex)
                {
                    ShowError("Failed to load collection:\n" + ex.Message);
                }
            }

            dialog.Destroy();
        }

        private void ShowError(string message)
        {
            using var md = new MessageDialog(
                this,
                DialogFlags.Modal,
                MessageType.Error,
                ButtonsType.Ok,
                message);

            md.Run();
            md.Destroy();
        }
    }
}
