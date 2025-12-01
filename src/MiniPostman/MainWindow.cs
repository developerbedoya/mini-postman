using System.Text;
using Gtk;

namespace MiniPostman;

public class MainWindow : Window
{
    private readonly ComboBoxText _methodCombo;
    private readonly Entry _urlEntry;
    private readonly Button _sendButton;

    private readonly TextView _requestHeadersView;
    private readonly TextView _requestBodyView;

    private readonly Label _statusLabel;
    private readonly TextView _responseHeadersView;
    private readonly TextView _responseBodyView;

    private readonly HttpClient _httpClient = new HttpClient();

    public MainWindow() : base("Mini Postman")
    {
        DefaultWidth = 900;
        DefaultHeight = 600;
        BorderWidth = 6;

        // === MAIN CONTAINER ===
        var mainBox = new VBox(false, 6);

        // === TOP BAR: METHOD + URL + SEND ===
        var topBox = new HBox(false, 6);

        _methodCombo = new ComboBoxText();
        foreach (var m in new[] { "GET", "POST", "PUT", "DELETE", "PATCH", "HEAD" })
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

        topBox.PackStart(_methodCombo, false, false, 0);
        topBox.PackStart(_urlEntry, true, true, 0);
        topBox.PackStart(_sendButton, false, false, 0);

        mainBox.PackStart(topBox, false, false, 0);

        // === NOTEBOOK: REQUEST / RESPONSE ===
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

        responseBox.PackStart(new Label("Response body"), false, false, 0);

        _responseBodyView = new TextView
        {
            Editable = false,
            Monospace = true
        };
        var respBodyScroll = new ScrolledWindow();
        respBodyScroll.Add(_responseBodyView);
        responseBox.PackStart(respBodyScroll, true, true, 0);

        notebook.AppendPage(responseBox, new Label("Response"));

        mainBox.PackStart(notebook, true, true, 0);

        Add(mainBox);

        DeleteEvent += (o, args) => Application.Quit();
    }

    // === SEND BUTTON HANDLER ===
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
            var response = await _httpClient.SendAsync(request);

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

            // Update UI from the GTK main thread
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
}