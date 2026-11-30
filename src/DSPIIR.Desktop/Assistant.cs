using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace DSPIIR.Desktop;

/// <summary>Цвета панели ассистента и окна провайдера (как плитки Sharpp: облако — акцент, локальный сервер — бирюзовый).</summary>
internal static class AssistantTheme
{
    public static readonly IBrush AccentSoft = new SolidColorBrush(Color.Parse("#E7EEFC"));
    public static readonly IBrush AccentText = new SolidColorBrush(Color.Parse("#1F4FB5"));
    public static readonly IBrush TealSoft = new SolidColorBrush(Color.Parse("#E2F4F1"));
    public static readonly IBrush TealText = new SolidColorBrush(Color.Parse("#11756A"));
    public static readonly IBrush Muted = new SolidColorBrush(Color.Parse("#6B7280"));
    public static readonly IBrush Card = new SolidColorBrush(Color.Parse("#F7F8FA"));
    public static readonly IBrush Line = new SolidColorBrush(Color.Parse("#E3E6EB"));
    public static readonly IBrush UserBubble = new SolidColorBrush(Color.Parse("#E7EEFC"));
    public static readonly IBrush Ok = new SolidColorBrush(Color.Parse("#16A34A"));
    public static readonly IBrush Bad = new SolidColorBrush(Color.Parse("#DC2626"));
}

/// <summary>
/// Окно «Модель и провайдер» (по образцу страницы «ИИ-агент» Sharpp): плитки серверов — облачные и локальные; адрес, модель и
/// «Проверить» (сервер запрашивает список моделей); ключ — сохраняется зашифрованным на стороне сервера DSPIIR (DPAPI) или
/// берется из переменной окружения. Все сохраняется по «OK» вызовом assistant_configure.
/// </summary>
public sealed class ProviderDialog : Window
{
    private readonly McpConnection _mcp;
    private readonly List<(ToggleButton Tile, JsonElement Backend)> _tiles = [];
    private readonly TextBox _endpoint = new() { Watermark = "адрес chat/completions" };
    private readonly AutoCompleteBox _model = new() { FilterMode = AutoCompleteFilterMode.Contains, MinimumPrefixLength = 0, Watermark = "модель" };
    private readonly TextBox _key = new() { PasswordChar = '•', Watermark = "вставьте ключ; пусто — не менять" };
    private readonly TextBox _variable = new() { Watermark = "переменная окружения" };
    private readonly TextBlock _keyState = new() { Foreground = AssistantTheme.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap };
    private readonly StackPanel _keyBlock = new() { Spacing = 4 };
    private readonly CheckBox _forget = new() { Content = "Удалить сохраненный ключ", FontSize = 12 };
    private JsonElement _current;
    private string _backend = "ollama";

    public ProviderDialog(McpConnection mcp)
    {
        _mcp = mcp;
        Title = "Ассистент: модель и провайдер";
        Width = 760;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Content = new TextBlock { Text = "Загрузка списка серверов...", Margin = new Thickness(20) };
        Opened += async (_, _) => await Load();
    }

    private async Task Load()
    {
        (bool err, string text) = await _mcp.CallAsync("assistant_providers", []);
        if (err)
        {
            Content = new TextBlock { Text = "Сервер DSPIIR не ответил: " + text, Margin = new Thickness(20), TextWrapping = TextWrapping.Wrap };
            return;
        }

        JsonElement r = JsonDocument.Parse(text).RootElement.Clone();
        _current = r.GetProperty("current");
        _backend = _current.GetProperty("backend").GetString()!;
        JsonElement[] all = [.. r.GetProperty("backends").EnumerateArray()];

        var page = new StackPanel { Margin = new Thickness(20), Spacing = 14 };
        page.Children.Add(new TextBlock { Text = "Где работает модель ассистента", FontSize = 18, FontWeight = FontWeight.SemiBold });
        page.Children.Add(Caption("Модель только переводит ТЗ из текста в параметры и объясняет ответ; все расчеты делают инструменты DSPIIR. " +
            "Локальный сервер (Ollama, LM Studio, vLLM) работает без сети и без ключа."));
        page.Children.Add(Group("Облачные", all.Where(b => !b.GetProperty("local").GetBoolean())));
        page.Children.Add(Group("Локальные", all.Where(b => b.GetProperty("local").GetBoolean())));

        var check = new Button { Content = "Проверить", MinHeight = 32, VerticalAlignment = VerticalAlignment.Bottom };
        check.Click += async (_, _) => await Check();
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 10 };
        Control ep = Field("Адрес", _endpoint);
        Grid.SetColumn(check, 1);
        row.Children.Add(ep);
        row.Children.Add(check);
        page.Children.Add(row);
        page.Children.Add(Field("Модель", _model));
        page.Children.Add(_status);

        var keys = new Grid { ColumnDefinitions = new ColumnDefinitions("3*,2*"), ColumnSpacing = 10 };
        Control vf = Field("Переменная с ключом", _variable);
        Grid.SetColumn(vf, 1);
        keys.Children.Add(Field("Ключ API", _key));
        keys.Children.Add(vf);
        _keyBlock.Children.Add(keys);
        _keyBlock.Children.Add(_forget);
        _keyBlock.Children.Add(_keyState);
        _keyBlock.Children.Add(Caption("Ключ хранится на этом компьютере зашифрованным для вашей учетной записи Windows (DPAPI) и в журнал MCP не попадает."));
        page.Children.Add(_keyBlock);

        var ok = Look.Primary(new Button { Content = "OK", MinWidth = 104, IsDefault = true });
        ok.Click += async (_, _) => await Save();
        var cancel = new Button { Content = "Отмена", MinWidth = 104, IsCancel = true };
        cancel.Click += (_, _) => Close(false);
        page.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } });
        Content = new ScrollViewer { Content = page, MaxHeight = 860 };
        Select(_backend, _current);
    }

    private Control Group(string title, IEnumerable<JsonElement> backends)
    {
        var grid = new UniformGrid { Columns = 4 };
        foreach (JsonElement b in backends)
        {
            ToggleButton tile = Tile(b);
            tile.Click += (_, _) => Select(b.GetProperty("id").GetString()!, null);
            _tiles.Add((tile, b));
            grid.Children.Add(tile);
        }

        return new StackPanel { Spacing = 6, Children = { new TextBlock { Text = title, Foreground = AssistantTheme.Muted }, grid } };
    }

    /// <summary>Плитка сервера: значок с буквами, название и «облако» или «локально, host:port» (как TileContent в Sharpp).</summary>
    private static ToggleButton Tile(JsonElement b)
    {
        bool local = b.GetProperty("local").GetBoolean();
        string endpoint = b.GetProperty("endpoint").GetString() ?? string.Empty;
        string where = !local ? "облако" : Uri.TryCreate(endpoint, UriKind.Absolute, out Uri? u) ? "локально, " + u.Authority : "локально";
        var badge = new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(10), Background = local ? AssistantTheme.TealSoft : AssistantTheme.AccentSoft,
            Child = new TextBlock
            {
                Text = b.GetProperty("mark").GetString(), FontWeight = FontWeight.Bold, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center, Foreground = local ? AssistantTheme.TealText : AssistantTheme.AccentText,
            },
        };
        var label = new StackPanel
        {
            Spacing = 1, Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = b.GetProperty("name").GetString(), FontWeight = FontWeight.SemiBold, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis },
                new TextBlock { Text = where, FontSize = 11.5, Foreground = AssistantTheme.Muted, TextTrimming = TextTrimming.CharacterEllipsis },
            },
        };
        DockPanel.SetDock(badge, Dock.Left);
        return new ToggleButton
        {
            Content = new DockPanel { Children = { badge, label } }, Margin = new Thickness(0, 0, 8, 8), Padding = new Thickness(10, 8),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Left, Tag = b.GetProperty("id").GetString(),
        };
    }

    private void Select(string id, JsonElement? current)
    {
        _backend = id;
        JsonElement b = _tiles.First(t => (string)t.Tile.Tag! == id).Backend;
        foreach ((ToggleButton t, _) in _tiles)
        {
            t.IsChecked = (string)t.Tag! == id;
        }

        _endpoint.Text = current?.GetProperty("endpoint").GetString() ?? b.GetProperty("endpoint").GetString();
        _model.Text = current?.GetProperty("model").GetString() ?? (b.TryGetProperty("defaultModel", out JsonElement dm) ? dm.GetString() : null) ?? string.Empty;
        _variable.Text = current?.GetProperty("keyVariable").GetString() ?? (b.TryGetProperty("keyVariable", out JsonElement kv) ? kv.GetString() : null) ?? string.Empty;
        _keyBlock.IsVisible = b.GetProperty("needsKey").GetBoolean();
        _keyState.Text = current != null ? "Ключ: " + current.Value.GetProperty("keySource").GetString() : string.Empty;
        _status.Text = string.Empty;
        _key.Text = string.Empty;
        _forget.IsChecked = false;
    }

    /// <summary>«Проверить»: сначала сохраняет набранное (без ключа, если он не введен), затем просит у сервера список моделей.</summary>
    private async Task Check()
    {
        _status.Foreground = AssistantTheme.Muted;
        _status.Text = "Проверка подключения...";
        if (!await Configure())
        {
            return;
        }

        (bool err, string text) = await _mcp.CallAsync("assistant_models", []);
        JsonElement r = JsonDocument.Parse(err ? "{\"ok\":false,\"models\":[],\"error\":" + JsonSerializer.Serialize(text) + "}" : text).RootElement.Clone();
        bool ok = r.GetProperty("ok").GetBoolean();
        string[] models = [.. r.GetProperty("models").EnumerateArray().Select(m => m.GetString()!)];
        _model.ItemsSource = models;
        _status.Foreground = ok ? AssistantTheme.Ok : AssistantTheme.Bad;
        _status.Text = ok ? $"● Подключено, моделей: {models.Length}" + (models.Length > 0 ? " — " + string.Join(", ", models.Take(8)) + (models.Length > 8 ? ", …" : string.Empty) : string.Empty)
            : "● Нет подключения: " + r.GetProperty("error").GetString();
    }

    private async Task<bool> Configure()
    {
        var args = new Dictionary<string, object?>
        {
            ["backend"] = _backend, ["endpoint"] = _endpoint.Text?.Trim(), ["model"] = _model.Text?.Trim(), ["keyVariable"] = _variable.Text?.Trim(),
        };
        if (_forget.IsChecked == true)
        {
            args["apiKey"] = string.Empty;
        }
        else if (!string.IsNullOrWhiteSpace(_key.Text))
        {
            args["apiKey"] = _key.Text.Trim();
        }

        (bool err, string text) = await _mcp.CallAsync("assistant_configure", args);
        if (err)
        {
            _status.Foreground = AssistantTheme.Bad;
            _status.Text = text;
            return false;
        }

        _keyState.Text = "Ключ: " + JsonDocument.Parse(text).RootElement.GetProperty("keySource").GetString();
        _key.Text = string.Empty;
        return true;
    }

    private async Task Save()
    {
        if (await Configure())
        {
            Close(true);
        }
    }

    private static Control Field(string label, Control input) =>
        new StackPanel { Spacing = 4, Children = { new TextBlock { Text = label, Foreground = AssistantTheme.Muted, FontSize = 12 }, input } };

    private static TextBlock Caption(string text) => new() { Text = text, Foreground = AssistantTheme.Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap };
}

/// <summary>
/// Панель ассистента (по образцу AgentPanel Sharpp): шапка с моделью и настройками, лента разговора — реплики человека справа,
/// ответы ассистента слева, под ответом карточки вызванных инструментов DSPIIR; поле вопроса (Ctrl+Enter — отправить).
/// Диалог хранит клиент: сервер получает реплики каждым запросом.
/// </summary>
public sealed class AssistantPanel : Border
{
    private readonly McpConnection _mcp;
    private readonly Func<JsonElement, Task> _applySynthesis;
    private readonly StackPanel _feed = new() { Spacing = 10, Margin = new Thickness(12) };
    private readonly ScrollViewer _scroll;
    private readonly TextBox _input = new()
    {
        AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 160,
        Watermark = "ТЗ или вопрос, например: «перевести 384 кГц в 44,1 кГц, полоса 4 кГц, ОСШ 60 дБ, Raspberry Pi Pico, Pico SDK»",
    };
    private readonly Button _send = new() { Content = "Отправить", HorizontalAlignment = HorizontalAlignment.Right };
    private readonly TextBlock _model = new() { Foreground = AssistantTheme.Muted, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
    private readonly List<(string Role, string Text)> _history = [];

    public AssistantPanel(McpConnection mcp, Func<JsonElement, Task> applySynthesis)
    {
        _mcp = mcp;
        _applySynthesis = applySynthesis;
        Width = 460;
        BorderBrush = AssistantTheme.Line;
        BorderThickness = new Thickness(1, 0, 0, 0);
        Background = Brushes.White;

        var settings = new Button { Content = "Модель…", Padding = new Thickness(10, 3), MinHeight = 28, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        settings.Click += async (_, _) => await OpenSettings();
        var clear = new Button { Content = "Новый диалог", Padding = new Thickness(10, 3), MinHeight = 28, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center };
        clear.Click += (_, _) => Clear();
        var header = new DockPanel { Margin = new Thickness(12, 10) };
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { clear, settings } };
        DockPanel.SetDock(buttons, Dock.Right);
        header.Children.Add(buttons);
        header.Children.Add(new StackPanel { Children = { new TextBlock { Text = "Ассистент", FontSize = 16, FontWeight = FontWeight.SemiBold }, _model } });

        _scroll = new ScrollViewer { Content = _feed };
        Look.Primary(_send);
        _send.Click += async (_, _) => await Send();
        _input.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter && e.KeyModifiers.HasFlag(KeyModifiers.Control))
            {
                e.Handled = true;
                await Send();
            }
        };
        var composer = new StackPanel { Spacing = 6, Margin = new Thickness(12), Children = { _input, _send } };

        var root = new DockPanel();
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(composer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(new Border { Height = 1, Background = AssistantTheme.Line, [DockPanel.DockProperty] = Dock.Top });
        root.Children.Add(composer);
        root.Children.Add(_scroll);
        Child = root;
        Welcome();
    }

    /// <summary>Строка модели в шапке.</summary>
    public async Task RefreshModel()
    {
        (bool err, string text) = await _mcp.CallAsync("assistant_providers", []);
        if (!err)
        {
            JsonElement c = JsonDocument.Parse(text).RootElement.GetProperty("current");
            _model.Text = $"{c.GetProperty("backend").GetString()} · {c.GetProperty("model").GetString() ?? "модель не задана"}";
        }
    }

    private async Task OpenSettings()
    {
        if (TopLevel.GetTopLevel(this) is Window w && await new ProviderDialog(_mcp).ShowDialog<bool>(w))
        {
            await RefreshModel();
        }
    }

    private void Welcome()
    {
        _feed.Children.Add(new TextBlock
        {
            TextWrapping = TextWrapping.Wrap, Foreground = AssistantTheme.Muted,
            Text = "Опишите ТЗ на тракт передискретизации обычными словами: частоты, полосу, требуемое ОСШ, плату и среду. " +
                   "Ассистент проверит ТЗ, синтезирует тракт инструментами DSPIIR и объяснит результат; если чего-то не хватает — спросит. " +
                   "Расчеты делает не модель, а инструменты: в карточках под ответом видно, что вызвано и что вернулось.",
        });
    }

    private void Clear()
    {
        _history.Clear();
        _feed.Children.Clear();
        Welcome();
    }

    /// <summary>Отправка вопроса (для прогона без экрана — с готовым текстом).</summary>
    public async Task Send(string? text = null)
    {
        string message = (text ?? _input.Text ?? string.Empty).Trim();
        if (message.Length == 0 || !_send.IsEnabled)
        {
            return;
        }

        _input.Text = string.Empty;
        _send.IsEnabled = false;
        _feed.Children.Add(UserBubble(message));
        var progress = new TextBlock { Foreground = AssistantTheme.Muted, FontStyle = FontStyle.Italic, Text = "Ассистент думает..." };
        _feed.Children.Add(progress);
        var started = DateTime.UtcNow;
        string step = "Ассистент думает и вызывает инструменты";
        void Tick() => progress.Text = $"{step}... {(DateTime.UtcNow - started).TotalSeconds:0} с";
        var timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        timer.Start();
        ScrollEnd();
        try
        {
            var args = new Dictionary<string, object?>
            {
                ["message"] = message, ["history"] = _history.Select(h => new { role = h.Role, text = h.Text }).ToArray(),
            };
            (bool err, string resp) = await _mcp.CallAsync("assistant_ask", args, m => Dispatcher.UIThread.Post(() =>
            {
                step = m;
                Tick();
            }));
            _feed.Children.Remove(progress);
            if (err)
            {
                _feed.Children.Add(new SelectableTextBlock { Text = "Ассистент недоступен: " + ErrorText(resp), Foreground = AssistantTheme.Bad, TextWrapping = TextWrapping.Wrap });
                return;
            }

            JsonElement r = JsonDocument.Parse(resp).RootElement.Clone();
            string answer = r.GetProperty("answer").GetString() ?? string.Empty;
            _history.Add(("user", message));
            _history.Add(("assistant", answer));
            _feed.Children.Add(AnswerBlock(r));
        }
        finally
        {
            timer.Stop();
            _send.IsEnabled = true;
            ScrollEnd();
        }
    }

    private static string ErrorText(string text)
    {
        int cut = text.StartsWith("An error occurred invoking", StringComparison.Ordinal) ? text.IndexOf("': ", StringComparison.Ordinal) : -1;
        return cut > 0 ? text[(cut + 3)..] : text;
    }

    private void ScrollEnd() => Dispatcher.UIThread.Post(() => _scroll.ScrollToEnd(), DispatcherPriority.Background);

    private static Control UserBubble(string text) => new Border
    {
        Background = AssistantTheme.UserBubble, CornerRadius = new CornerRadius(12, 12, 2, 12), Padding = new Thickness(12, 8),
        HorizontalAlignment = HorizontalAlignment.Right, MaxWidth = 380,
        Child = new SelectableTextBlock { Text = text, TextWrapping = TextWrapping.Wrap },
    };

    private Control AnswerBlock(JsonElement r)
    {
        var block = new StackPanel { Spacing = 6 };
        JsonElement[] calls = [.. r.GetProperty("toolCalls").EnumerateArray()];
        foreach (JsonElement c in calls)
        {
            block.Children.Add(ToolCard(c));
        }

        block.Children.Add(new SelectableTextBlock { Text = Plain(r.GetProperty("answer").GetString() ?? string.Empty), TextWrapping = TextWrapping.Wrap, LineHeight = 20 });
        block.Children.Add(new TextBlock
        {
            Foreground = AssistantTheme.Muted, FontSize = 11.5,
            Text = $"{r.GetProperty("backend").GetString()} · {r.GetProperty("model").GetString()} · {r.GetProperty("elapsedSeconds").GetDouble():0.0} с · шагов {r.GetProperty("steps").GetInt32()}",
        });

        // Тракт синтезирован — перенести ТЗ на вкладку «Тракт ПЧД» (там синтез повторится детерминированно и откроется код)
        JsonElement? synth = calls.Where(c => c.GetProperty("tool").GetString() == "resampler_synthesize" && !c.GetProperty("error").GetBoolean())
            .Select(c => (JsonElement?)c).LastOrDefault();
        if (synth is JsonElement s)
        {
            var open = new Button { Content = "Открыть ТЗ на вкладке «Тракт ПЧД»", Margin = new Thickness(0, 4, 0, 0) };
            open.Click += async (_, _) => await _applySynthesis(JsonDocument.Parse(s.GetProperty("arguments").GetString()!).RootElement.Clone());
            block.Children.Add(open);
        }

        return block;
    }

    /// <summary>Карточка вызова инструмента: имя, аргументы, краткий итог; точка — успех или ошибка.</summary>
    private static Control ToolCard(JsonElement c)
    {
        bool error = c.GetProperty("error").GetBoolean();
        string args = c.GetProperty("arguments").GetString() ?? string.Empty;
        try
        {
            using JsonDocument d = JsonDocument.Parse(args);
            args = string.Join(", ", d.RootElement.EnumerateObject().Select(p => $"{p.Name} = {p.Value}"));
        }
        catch (JsonException)
        {
        }

        var head = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 6,
            Children =
            {
                new TextBlock { Text = "●", Foreground = error ? AssistantTheme.Bad : AssistantTheme.Ok, FontSize = 10, VerticalAlignment = VerticalAlignment.Center },
                new TextBlock { Text = c.GetProperty("tool").GetString(), FontFamily = new FontFamily("Consolas, monospace"), FontWeight = FontWeight.SemiBold, FontSize = 12.5 },
            },
        };
        return new Border
        {
            Background = AssistantTheme.Card, BorderBrush = AssistantTheme.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            Padding = new Thickness(10, 6),
            Child = new StackPanel
            {
                Spacing = 2,
                Children =
                {
                    head,
                    new TextBlock { Text = args, FontSize = 11.5, Foreground = AssistantTheme.Muted, TextWrapping = TextWrapping.Wrap },
                    new TextBlock { Text = "→ " + c.GetProperty("result").GetString(), FontSize = 11.5, TextWrapping = TextWrapping.Wrap },
                },
            },
        };
    }

    /// <summary>Ответ модели в разметке Markdown показывается простым текстом: заголовки и выделение без служебных знаков.</summary>
    private static string Plain(string md) =>
        string.Join("\n", md.Replace("**", string.Empty).Split('\n').Select(l => l.TrimStart().StartsWith('#') ? l.TrimStart('#', ' ') : l)).Trim();
}
