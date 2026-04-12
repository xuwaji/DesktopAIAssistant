using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Button = System.Windows.Controls.Button;
using Color = System.Windows.Media.Color;
using ComboBox = System.Windows.Controls.ComboBox;
using Forms = System.Windows.Forms;
using OpenFileDialog = Microsoft.Win32.OpenFileDialog;

namespace DesktopAIAssistant.ControlHost;

public partial class MainWindow : Window
{
    private readonly RuntimeConnectionSettings runtimeConnection;
    private readonly RuntimeApiClient runtimeClient;
    private readonly DispatcherTimer refreshTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly Dictionary<string, string> launchArgs;
    private readonly Brush accentBrush = new SolidColorBrush(Color.FromRgb(0x24, 0x83, 0xF6));
    private readonly Brush chipBrush = new SolidColorBrush(Color.FromRgb(0xF3, 0xF5, 0xF9));
    private readonly Brush darkTextBrush = new SolidColorBrush(Color.FromRgb(0x33, 0x42, 0x57));
    private readonly Brush whiteBrush = Brushes.White;
    private PanelBootstrapResponse? bootstrap;
    private ConversationSessionSummary? selectedSession;
    private ChatModelProfile? selectedModel;
    private CharacterProfileOption? selectedCharacter;
    private RoleSkillOption? selectedRoleSkill;
    private TaskProfileOption? selectedTask;
    private BundleProfileOption? selectedBundle;
    private bool suppressSessionSelectionChanged;
    private string currentCenter = "integration";
    private string currentStudioTab = "character";

    public MainWindow()
    {
        InitializeComponent();
        launchArgs = ParseLaunchArguments(Environment.GetCommandLineArgs());
        runtimeConnection = RuntimeConnectionSettings.Resolve(launchArgs);
        runtimeClient = new RuntimeApiClient(runtimeConnection);
        refreshTimer.Tick += async (_, _) => await RefreshBootstrapAsync();
        ResetModelEditor();
        ResetCharacterEditor();
        ResetTaskEditor();
        ResetBundleEditor();
        SelectMainCenter("integration");
        SelectStudioTab("character");
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        refreshTimer.Start();
        await RefreshBootstrapAsync();
        ApplyLaunchNavigation();
    }

    protected override void OnClosed(EventArgs e)
    {
        refreshTimer.Stop();
        runtimeClient.Dispose();
        base.OnClosed(e);
    }

    private async Task RefreshBootstrapAsync()
    {
        try
        {
            PanelBootstrapResponse response = await runtimeClient.GetPanelBootstrapAsync();
            if (!response.Success)
            {
                StatusTextBlock.Text = $"Runtime 连接失败：{response.Error}\n{runtimeConnection.DisplayLabel}";
                return;
            }

            bootstrap = response;
            ApplyBootstrap(response);
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"Runtime 连接失败：{exception.Message}\n{runtimeConnection.DisplayLabel}";
        }
    }

    private void ApplyBootstrap(PanelBootstrapResponse response)
    {
        StatusTextBlock.Text = $"Runtime 已连接 · {NormalizePanelLabel(response.ActivePanel)}\n{runtimeConnection.DisplayLabel}";
        CurrentModeTextBlock.Text = $"模式：{ToModeDisplayName(response.CurrentMode)}";
        CurrentThreadTextBlock.Text = $"线程：{(string.IsNullOrWhiteSpace(response.ActiveThreadId) ? "-" : response.ActiveThreadId)}";
        ActiveSectionTextBlock.Text = BuildActiveSectionText(response);
        CurrentConversationTextBox.Text = FormatMessages(response.CurrentMessages);
        SessionListBox.ItemsSource = response.Sessions;
        CurrentSessionTitleTextBlock.Text = string.IsNullOrWhiteSpace(response.CurrentSession?.ListTitle)
            ? "当前未选中会话"
            : response.CurrentSession.ListTitle;
        CurrentSessionMetaTextBlock.Text = BuildCurrentSessionMeta(response);
        IntegrationSummaryTextBlock.Text = BuildIntegrationSummary(response);
        RuntimeSummaryTextBox.Text = PrettyPrintJson(response.Runtime);

        ApplyRemoteWorkspaceState(response);
        ApplyModelSources(response);
        ApplyRoleSkillSources(response);
        ApplyCharacterSources(response);
        ApplyTaskSources(response);
        ApplyBundleSources(response);
        RestoreSelectedSession(response);
        UpdateSelectionSummary(response);
    }

    private void ApplyLaunchNavigation()
    {
        if (!launchArgs.TryGetValue("section", out string? section) || string.IsNullOrWhiteSpace(section))
        {
            return;
        }

        string normalizedSection = section.Trim().ToLowerInvariant();
        if (normalizedSection is "integration" or "models" or "audio")
        {
            SelectMainCenter("integration");
            return;
        }

        SelectMainCenter("studio");
        SelectStudioTab(normalizedSection switch
        {
            "task" => "task",
            "bundle" => "bundle",
            _ => "character",
        });
    }

    private static Dictionary<string, string> ParseLaunchArguments(string[] args)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < args.Length - 1; index++)
        {
            if (!args[index].StartsWith("--", StringComparison.Ordinal))
            {
                continue;
            }

            values[args[index][2..]] = args[index + 1];
            index++;
        }

        return values;
    }

    private static string ToModeDisplayName(string mode)
    {
        string normalized = (mode ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "companion" => "陪伴",
            "coding" => "编程",
            "agent" => "编程",
            "execute" => "编程",
            _ => "聊天",
        };
    }

    private static string NormalizePanelLabel(string panel)
    {
        string normalized = (panel ?? string.Empty).Trim().ToLowerInvariant();
        return normalized switch
        {
            "history" => "历史会话",
            "tasks" => "任务中心",
            "settings" => "设置页",
            "avatar" => "人物外观",
            _ => "当前会话",
        };
    }

    private void ApplyRemoteWorkspaceState(PanelBootstrapResponse response)
    {
        string activePanel = (response.ActivePanel ?? string.Empty).Trim().ToLowerInvariant();
        string section = (response.SelectedSettingsSection ?? string.Empty).Trim().ToLowerInvariant();
        if (activePanel is not ("settings" or "avatar"))
        {
            return;
        }

        if (section is "integration" or "models" or "audio" or "")
        {
            SelectMainCenter("integration");
            return;
        }

        SelectMainCenter("studio");
        SelectStudioTab(section switch
        {
            "task" => "task",
            "bundle" => "bundle",
            _ => "character",
        });
    }

    private void SelectMainCenter(string center)
    {
        currentCenter = center == "studio" ? "studio" : "integration";
        IntegrationCenterPanel.Visibility = currentCenter == "integration" ? Visibility.Visible : Visibility.Collapsed;
        StudioCenterPanel.Visibility = currentCenter == "studio" ? Visibility.Visible : Visibility.Collapsed;
        SetSegmentState(IntegrationCenterButton, currentCenter == "integration");
        SetSegmentState(StudioCenterButton, currentCenter == "studio");
        UpdateSelectionSummary(bootstrap);
    }

    private void SelectStudioTab(string tab)
    {
        currentStudioTab = tab switch
        {
            "task" => "task",
            "bundle" => "bundle",
            _ => "character",
        };

        CharacterWorkspacePanel.Visibility = currentStudioTab == "character" ? Visibility.Visible : Visibility.Collapsed;
        TaskWorkspacePanel.Visibility = currentStudioTab == "task" ? Visibility.Visible : Visibility.Collapsed;
        BundleWorkspacePanel.Visibility = currentStudioTab == "bundle" ? Visibility.Visible : Visibility.Collapsed;

        SetSegmentState(CharacterTabButton, currentStudioTab == "character");
        SetSegmentState(TaskTabButton, currentStudioTab == "task");
        SetSegmentState(BundleTabButton, currentStudioTab == "bundle");
        UpdateSelectionSummary(bootstrap);
    }

    private void SetSegmentState(Button button, bool selected)
    {
        button.Background = selected ? accentBrush : chipBrush;
        button.Foreground = selected ? whiteBrush : darkTextBrush;
        button.BorderBrush = selected ? accentBrush : chipBrush;
    }

    private static string FormatMessages(IEnumerable<ConversationHistoryMessage>? messages)
    {
        if (messages == null)
        {
            return "暂无消息。";
        }

        StringBuilder builder = new();
        foreach (ConversationHistoryMessage message in messages)
        {
            string speaker = message.Role switch
            {
                "assistant" => "助手",
                "system" => "系统",
                _ => "你",
            };

            string timestamp = message.CreatedAt;
            if (DateTime.TryParse(message.CreatedAt, out DateTime parsed))
            {
                timestamp = parsed.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss");
            }

            builder.AppendLine($"[{timestamp}] {speaker}");
            builder.AppendLine(message.Content);
            builder.AppendLine();
        }

        return builder.Length == 0 ? "暂无消息。" : builder.ToString().TrimEnd();
    }

    private static string PrettyPrintJson(JsonElement element)
    {
        if (element.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return "Runtime 摘要暂不可用。";
        }

        return JsonSerializer.Serialize(element, new JsonSerializerOptions { WriteIndented = true });
    }

    private static string JoinLines(IEnumerable<string>? items) =>
        items == null
            ? string.Empty
            : string.Join(Environment.NewLine, items.Where(item => !string.IsNullOrWhiteSpace(item)).Select(item => item.Trim()));

    private static List<string> ParseMultilineList(string text) =>
        (text ?? string.Empty)
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(item => item.Trim())
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .ToList();

    private static string FormatDictionary(IDictionary<string, string>? values)
    {
        if (values == null || values.Count == 0)
        {
            return string.Empty;
        }

        return string.Join(
            Environment.NewLine,
            values
                .Where(item => !string.IsNullOrWhiteSpace(item.Key) && !string.IsNullOrWhiteSpace(item.Value))
                .Select(item => $"{item.Key}={item.Value}"));
    }

    private static Dictionary<string, string> ParseDictionary(string text)
    {
        Dictionary<string, string> values = new(StringComparer.OrdinalIgnoreCase);
        foreach (string rawLine in (text ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
        {
            string line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string[] parts = line.Split(new[] { '=', ':' }, 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && !string.IsNullOrWhiteSpace(parts[0]) && !string.IsNullOrWhiteSpace(parts[1]))
            {
                values[parts[0]] = parts[1];
            }
        }

        return values;
    }

    private void ApplyModelSources(PanelBootstrapResponse response)
    {
        List<ChatModelProfile> models = response.Models ?? new List<ChatModelProfile>();
        ModelsListBox.ItemsSource = models;

        string preferredModelId = selectedModel?.Id ?? response.DefaultModelId ?? string.Empty;
        selectedModel = models.FirstOrDefault(item => item.Id == preferredModelId) ?? models.FirstOrDefault();
        ModelsListBox.SelectedItem = selectedModel;
        PopulateModelEditor(selectedModel);

        TaskChatModelComboBox.ItemsSource = models;
        TaskAgentModelComboBox.ItemsSource = models;
        TaskCodingModelComboBox.ItemsSource = models;

        List<ModelChoiceOption> overrideChoices = BuildOverrideChoices(models);
        SessionChatOverrideComboBox.ItemsSource = overrideChoices;
        SessionAgentOverrideComboBox.ItemsSource = overrideChoices.ToList();
        SessionCodingOverrideComboBox.ItemsSource = overrideChoices.ToList();
    }

    private void ApplyRoleSkillSources(PanelBootstrapResponse response)
    {
        List<RoleSkillOption> skills = response.RoleSkills ?? new List<RoleSkillOption>();
        RoleSkillListBox.ItemsSource = skills;
        CharacterRoleSkillComboBox.ItemsSource = skills;

        string preferredId = selectedRoleSkill?.Id ?? response.CurrentRoleSkillId ?? string.Empty;
        selectedRoleSkill = skills.FirstOrDefault(item => item.Id == preferredId) ?? skills.FirstOrDefault();
        RoleSkillListBox.SelectedItem = selectedRoleSkill;
        UpdateRoleSkillStatus(response);
    }

    private void ApplyCharacterSources(PanelBootstrapResponse response)
    {
        List<CharacterProfileOption> profiles = response.CharacterProfiles ?? new List<CharacterProfileOption>();
        CharacterListBox.ItemsSource = profiles;
        CharacterVoiceComboBox.ItemsSource = response.VoiceProfiles ?? new List<VoiceProfileOption>();
        CharacterAvatarComboBox.ItemsSource = response.AvatarPresets ?? new List<AvatarPresetOption>();
        BundleCharacterComboBox.ItemsSource = profiles;

        string preferredId = selectedCharacter?.Id ?? response.CurrentCharacterProfileId ?? string.Empty;
        selectedCharacter = profiles.FirstOrDefault(item => item.Id == preferredId) ?? profiles.FirstOrDefault();
        CharacterListBox.SelectedItem = selectedCharacter;
        PopulateCharacterEditor(selectedCharacter);
    }

    private void ApplyTaskSources(PanelBootstrapResponse response)
    {
        List<TaskProfileOption> profiles = response.TaskProfiles ?? new List<TaskProfileOption>();
        TaskProfileListBox.ItemsSource = profiles;
        BundleTaskComboBox.ItemsSource = profiles;

        string preferredId = selectedTask?.Id ?? response.CurrentTaskProfileId ?? string.Empty;
        selectedTask = profiles.FirstOrDefault(item => item.Id == preferredId) ?? profiles.FirstOrDefault();
        TaskProfileListBox.SelectedItem = selectedTask;
        PopulateTaskEditor(selectedTask);
        PopulateSessionOverrideEditor(response);
    }

    private void ApplyBundleSources(PanelBootstrapResponse response)
    {
        List<BundleProfileOption> profiles = response.Bundles ?? new List<BundleProfileOption>();
        BundleListBox.ItemsSource = profiles;

        string preferredId = selectedBundle?.Id ?? response.CurrentBundleId ?? string.Empty;
        selectedBundle = profiles.FirstOrDefault(item => item.Id == preferredId) ?? profiles.FirstOrDefault();
        BundleListBox.SelectedItem = selectedBundle;
        PopulateBundleEditor(selectedBundle);
    }

    private void PopulateSessionOverrideEditor(PanelBootstrapResponse response)
    {
        SelectOverrideChoice(SessionChatOverrideComboBox, response.SessionModelOverrides.TryGetValue("chat", out string? chatOverride) ? chatOverride : string.Empty);
        SelectOverrideChoice(SessionAgentOverrideComboBox, response.SessionModelOverrides.TryGetValue("agent", out string? agentOverride) ? agentOverride : string.Empty);
        SelectOverrideChoice(SessionCodingOverrideComboBox, response.SessionModelOverrides.TryGetValue("coding", out string? codingOverride) ? codingOverride : string.Empty);
    }

    private static List<ModelChoiceOption> BuildOverrideChoices(IEnumerable<ChatModelProfile> models)
    {
        List<ModelChoiceOption> options = new()
        {
            new ModelChoiceOption(string.Empty, "跟随任务默认"),
        };
        options.AddRange(models.Select(model => new ModelChoiceOption(model.Id, model.DisplayName)));
        return options;
    }

    private static void SelectOverrideChoice(ComboBox comboBox, string modelId)
    {
        if (comboBox.ItemsSource is not IEnumerable<ModelChoiceOption> options)
        {
            comboBox.SelectedItem = null;
            return;
        }

        comboBox.SelectedItem = options.FirstOrDefault(item => string.Equals(item.Id, modelId ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            ?? options.FirstOrDefault();
    }

    private string BuildActiveSectionText(PanelBootstrapResponse response)
    {
        string centerLabel = currentCenter == "integration" ? "接入中心" : "模型 / 人物中心";
        string tabLabel = currentCenter == "integration"
            ? "供应商配置"
            : currentStudioTab switch
            {
                "task" => "任务",
                "bundle" => "一键配套",
                _ => "人物",
            };

        string remote = string.IsNullOrWhiteSpace(response.SelectedSettingsSection)
            ? NormalizePanelLabel(response.ActivePanel)
            : response.SelectedSettingsSection;
        return $"{centerLabel} · {tabLabel}\n后端焦点：{remote}";
    }

    private string BuildCurrentSessionMeta(PanelBootstrapResponse response)
    {
        StringBuilder builder = new();
        builder.AppendLine($"当前模式：{ToModeDisplayName(response.CurrentMode)}");
        builder.AppendLine($"当前人物：{GetCharacterDisplayName(response.CurrentCharacterProfileId)}");
        builder.AppendLine($"当前角色 Skill：{GetRoleSkillDisplayName(response.CurrentRoleSkillId)}");
        builder.AppendLine($"当前任务：{GetTaskDisplayName(response.CurrentTaskProfileId)}");
        builder.AppendLine($"当前配套：{GetBundleDisplayName(response.CurrentBundleId)}");
        builder.AppendLine($"当前语音：{GetVoiceDisplayName(response.CurrentVoiceProfileId)}");
        builder.AppendLine($"当前外观：{GetAvatarDisplayName(response.CurrentAvatarPresetId)}");
        builder.AppendLine($"默认 Chat：{response.DefaultModelName}");
        builder.AppendLine($"默认 Agent：{response.DefaultAgentModelName}");
        builder.AppendLine($"默认 Coding：{response.DefaultCodingModelName}");
        return builder.ToString().TrimEnd();
    }

    private string BuildIntegrationSummary(PanelBootstrapResponse response)
    {
        StringBuilder builder = new();
        builder.AppendLine($"Runtime 地址：{runtimeConnection.BaseUrl}");
        builder.AppendLine($"连接来源：{runtimeConnection.Source}");
        builder.AppendLine($"认证头：{(string.IsNullOrWhiteSpace(runtimeConnection.AuthToken) ? "未设置" : runtimeConnection.AuthHeader)}");
        builder.AppendLine($"供应商数量：{response.Models.Count}");
        builder.AppendLine($"TTS Provider：{response.IntegrationStatus.TtsProvider}");
        builder.AppendLine($"STT Provider：{response.IntegrationStatus.SttProvider}");
        builder.AppendLine($"Executor：{(response.IntegrationStatus.ExecutorEnabled ? "已启用" : "未启用")}");
        builder.AppendLine($"默认设备：{(string.IsNullOrWhiteSpace(response.IntegrationStatus.ExecutorDefaultDeviceId) ? "-" : response.IntegrationStatus.ExecutorDefaultDeviceId)}");
        builder.AppendLine($"默认聊天模型：{response.DefaultModelName}");
        builder.AppendLine($"默认 Agent 模型：{response.DefaultAgentModelName}");
        return builder.ToString().TrimEnd();
    }

    private string BuildSelectionSummary(PanelBootstrapResponse? response)
    {
        if (response == null)
        {
            return "等待 Runtime 面板状态。";
        }

        if (currentCenter == "integration")
        {
            if (selectedModel == null)
            {
                return "当前未选中供应商。";
            }

            return $"供应商：{selectedModel.DisplayName}\nProvider：{selectedModel.Provider}\nBase URL：{selectedModel.ApiUrl}\n模型：{selectedModel.Model}\n聊天默认：{(selectedModel.IsDefault ? "是" : "否")}\nAgent 默认：{(selectedModel.IsAgentDefault ? "是" : "否")}";
        }

        if (currentStudioTab == "task")
        {
            if (selectedTask == null)
            {
                return "当前未选中任务。";
            }

            return $"任务：{selectedTask.DisplayName}\nChat：{GetModelDisplayName(selectedTask.DefaultChatModelId)}\nAgent：{GetModelDisplayName(selectedTask.DefaultAgentModelId)}\nCoding：{GetModelDisplayName(selectedTask.DefaultCodingModelId)}\n工具策略：{(string.IsNullOrWhiteSpace(selectedTask.ToolPolicy) ? "-" : selectedTask.ToolPolicy)}";
        }

        if (currentStudioTab == "bundle")
        {
            if (selectedBundle == null)
            {
                return "当前未选中配套包。";
            }

            int tagCount = selectedBundle.Tags?.Count ?? 0;
            return $"配套：{selectedBundle.DisplayName}\n人物：{GetCharacterDisplayName(selectedBundle.CharacterProfileId)}\n任务：{GetTaskDisplayName(selectedBundle.TaskProfileId)}\n标签：{(tagCount == 0 ? "-" : string.Join(" / ", selectedBundle.Tags))}";
        }

        if (selectedCharacter == null)
        {
            return "当前未选中人物。";
        }

        int exampleCount = selectedCharacter.ExampleDialogues?.Count ?? 0;
        int forbiddenCount = selectedCharacter.ForbiddenPatterns?.Count ?? 0;
        return $"人物：{selectedCharacter.DisplayName}\n角色 Skill：{GetRoleSkillDisplayName(selectedCharacter.RoleSkillId)}\n语音：{GetVoiceDisplayName(selectedCharacter.VoiceProfileId)}\n外观：{GetAvatarDisplayName(selectedCharacter.AvatarPresetId)}\n示例数：{exampleCount}\n禁忌数：{forbiddenCount}";
    }

    private void UpdateSelectionSummary(PanelBootstrapResponse? response)
    {
        CurrentSelectionSummaryTextBlock.Text = BuildSelectionSummary(response);
    }

    private void UpdateRoleSkillStatus(PanelBootstrapResponse? response)
    {
        if (RoleSkillStatusTextBlock == null)
        {
            return;
        }

        if (response == null)
        {
            RoleSkillStatusTextBlock.Text = "等待 Runtime 角色 Skill 状态。";
            return;
        }

        string currentName = GetRoleSkillDisplayName(response.CurrentRoleSkillId);
        string selectedName = selectedRoleSkill?.DisplayName ?? "-";
        string validation = selectedRoleSkill == null
            ? "-"
            : string.IsNullOrWhiteSpace(selectedRoleSkill.ValidationStatus) ? "unknown" : selectedRoleSkill.ValidationStatus;
        RoleSkillStatusTextBlock.Text = $"当前：{currentName}\n选中：{selectedName} · {validation}";
    }

    private void ResetModelEditor()
    {
        ModelNameTextBox.Text = string.Empty;
        ModelProviderTextBox.Text = "openai_compatible";
        ModelApiUrlTextBox.Text = "http://127.0.0.1:11434/v1";
        ModelApiKeyTextBox.Text = string.Empty;
        ModelIdTextBox.Text = string.Empty;
        TemperatureTextBox.Text = "0.25";
        MaxTokensTextBox.Text = "640";
        EnabledCheckBox.IsChecked = true;
        DefaultChatCheckBox.IsChecked = false;
        DefaultAgentCheckBox.IsChecked = false;
    }

    private void PopulateModelEditor(ChatModelProfile? model)
    {
        if (model == null)
        {
            ResetModelEditor();
            return;
        }

        ModelNameTextBox.Text = model.Name;
        ModelProviderTextBox.Text = "openai_compatible";
        ModelApiUrlTextBox.Text = model.ApiUrl;
        ModelApiKeyTextBox.Text = model.ApiKey;
        ModelIdTextBox.Text = model.Model;
        TemperatureTextBox.Text = model.Temperature.ToString("0.##");
        MaxTokensTextBox.Text = model.MaxTokens.ToString();
        EnabledCheckBox.IsChecked = model.Enabled;
        DefaultChatCheckBox.IsChecked = model.IsDefault;
        DefaultAgentCheckBox.IsChecked = model.IsAgentDefault;
    }

    private ChatModelUpsertRequest BuildModelUpsertRequest()
    {
        double.TryParse(TemperatureTextBox.Text, out double temperature);
        int.TryParse(MaxTokensTextBox.Text, out int maxTokens);

        return new ChatModelUpsertRequest
        {
            Id = selectedModel?.Id ?? string.Empty,
            Name = ModelNameTextBox.Text.Trim(),
            Provider = "openai_compatible",
            ApiUrl = ModelApiUrlTextBox.Text.Trim(),
            ApiKey = ModelApiKeyTextBox.Text.Trim(),
            Model = ModelIdTextBox.Text.Trim(),
            Enabled = EnabledCheckBox.IsChecked ?? true,
            Temperature = temperature <= 0 ? 0.25d : temperature,
            MaxTokens = maxTokens <= 0 ? 640 : maxTokens,
            SetAsDefault = DefaultChatCheckBox.IsChecked ?? false,
            SetAsAgentDefault = DefaultAgentCheckBox.IsChecked ?? false,
        };
    }

    private void ResetCharacterEditor()
    {
        CharacterNameTextBox.Text = string.Empty;
        CharacterIdentityTextBox.Text = string.Empty;
        CharacterRelationshipTextBox.Text = string.Empty;
        CharacterSpeechRulesTextBox.Text = string.Empty;
        CharacterForbiddenTextBox.Text = string.Empty;
        CharacterExampleDialoguesTextBox.Text = string.Empty;
        CharacterSetCurrentCheckBox.IsChecked = false;
        CharacterVoiceComboBox.SelectedItem = null;
        CharacterAvatarComboBox.SelectedItem = null;
        CharacterRoleSkillComboBox.SelectedItem = null;
    }

    private void PopulateCharacterEditor(CharacterProfileOption? profile)
    {
        if (profile == null)
        {
            ResetCharacterEditor();
            return;
        }

        CharacterNameTextBox.Text = profile.Name;
        CharacterIdentityTextBox.Text = profile.IdentityPrompt;
        CharacterRelationshipTextBox.Text = profile.RelationshipPrompt;
        CharacterSpeechRulesTextBox.Text = JoinLines(profile.SpeechStyleRules);
        CharacterForbiddenTextBox.Text = JoinLines(profile.ForbiddenPatterns);
        CharacterExampleDialoguesTextBox.Text = JoinLines(profile.ExampleDialogues);
        CharacterSetCurrentCheckBox.IsChecked = bootstrap != null && bootstrap.CurrentCharacterProfileId == profile.Id;
        CharacterVoiceComboBox.SelectedItem = (bootstrap?.VoiceProfiles ?? new List<VoiceProfileOption>()).FirstOrDefault(item => item.Id == profile.VoiceProfileId);
        CharacterAvatarComboBox.SelectedItem = (bootstrap?.AvatarPresets ?? new List<AvatarPresetOption>()).FirstOrDefault(item => item.Id == profile.AvatarPresetId);
        CharacterRoleSkillComboBox.SelectedItem = (bootstrap?.RoleSkills ?? new List<RoleSkillOption>()).FirstOrDefault(item => item.Id == profile.RoleSkillId);
    }

    private object BuildCharacterPayload()
    {
        VoiceProfileOption? voice = CharacterVoiceComboBox.SelectedItem as VoiceProfileOption;
        AvatarPresetOption? avatar = CharacterAvatarComboBox.SelectedItem as AvatarPresetOption;
        RoleSkillOption? roleSkill = CharacterRoleSkillComboBox.SelectedItem as RoleSkillOption;
        return new
        {
            name = CharacterNameTextBox.Text.Trim(),
            identity_prompt = CharacterIdentityTextBox.Text.Trim(),
            relationship_prompt = CharacterRelationshipTextBox.Text.Trim(),
            speech_style_rules = ParseMultilineList(CharacterSpeechRulesTextBox.Text),
            forbidden_patterns = ParseMultilineList(CharacterForbiddenTextBox.Text),
            example_dialogues = ParseMultilineList(CharacterExampleDialoguesTextBox.Text),
            voice_profile_id = voice?.Id ?? string.Empty,
            avatar_preset_id = avatar?.Id ?? string.Empty,
            role_skill_id = roleSkill?.Id ?? string.Empty,
            set_as_current = CharacterSetCurrentCheckBox.IsChecked ?? false,
        };
    }

    private void ResetTaskEditor()
    {
        TaskNameTextBox.Text = string.Empty;
        TaskDescriptionTextBox.Text = string.Empty;
        TaskRoutingOverridesTextBox.Text = string.Empty;
        TaskToolPolicyTextBox.Text = string.Empty;
        TaskSetCurrentCheckBox.IsChecked = false;
        TaskChatModelComboBox.SelectedItem = null;
        TaskAgentModelComboBox.SelectedItem = null;
        TaskCodingModelComboBox.SelectedItem = null;
    }

    private void PopulateTaskEditor(TaskProfileOption? profile)
    {
        if (profile == null)
        {
            ResetTaskEditor();
            return;
        }

        TaskNameTextBox.Text = profile.Name;
        TaskDescriptionTextBox.Text = profile.Description;
        TaskRoutingOverridesTextBox.Text = FormatDictionary(profile.RoutingOverrides);
        TaskToolPolicyTextBox.Text = profile.ToolPolicy;
        TaskSetCurrentCheckBox.IsChecked = bootstrap != null && bootstrap.CurrentTaskProfileId == profile.Id;
        TaskChatModelComboBox.SelectedItem = (bootstrap?.Models ?? new List<ChatModelProfile>()).FirstOrDefault(item => item.Id == profile.DefaultChatModelId);
        TaskAgentModelComboBox.SelectedItem = (bootstrap?.Models ?? new List<ChatModelProfile>()).FirstOrDefault(item => item.Id == profile.DefaultAgentModelId);
        TaskCodingModelComboBox.SelectedItem = (bootstrap?.Models ?? new List<ChatModelProfile>()).FirstOrDefault(item => item.Id == profile.DefaultCodingModelId);
    }

    private object BuildTaskPayload()
    {
        ChatModelProfile? chatModel = TaskChatModelComboBox.SelectedItem as ChatModelProfile;
        ChatModelProfile? agentModel = TaskAgentModelComboBox.SelectedItem as ChatModelProfile;
        ChatModelProfile? codingModel = TaskCodingModelComboBox.SelectedItem as ChatModelProfile;
        return new
        {
            name = TaskNameTextBox.Text.Trim(),
            description = TaskDescriptionTextBox.Text.Trim(),
            default_chat_model_id = chatModel?.Id ?? string.Empty,
            default_agent_model_id = agentModel?.Id ?? string.Empty,
            default_coding_model_id = codingModel?.Id ?? string.Empty,
            routing_overrides = ParseDictionary(TaskRoutingOverridesTextBox.Text),
            tool_policy = TaskToolPolicyTextBox.Text.Trim(),
            set_as_current = TaskSetCurrentCheckBox.IsChecked ?? false,
        };
    }

    private void ResetBundleEditor()
    {
        BundleNameTextBox.Text = string.Empty;
        BundleDescriptionTextBox.Text = string.Empty;
        BundleTagsTextBox.Text = string.Empty;
        BundleSetCurrentCheckBox.IsChecked = false;
        BundleCharacterComboBox.SelectedItem = null;
        BundleTaskComboBox.SelectedItem = null;
    }

    private void PopulateBundleEditor(BundleProfileOption? bundle)
    {
        if (bundle == null)
        {
            ResetBundleEditor();
            return;
        }

        BundleNameTextBox.Text = bundle.Name;
        BundleDescriptionTextBox.Text = bundle.Description;
        BundleTagsTextBox.Text = JoinLines(bundle.Tags);
        BundleSetCurrentCheckBox.IsChecked = bootstrap != null && bootstrap.CurrentBundleId == bundle.Id;
        BundleCharacterComboBox.SelectedItem = (bootstrap?.CharacterProfiles ?? new List<CharacterProfileOption>()).FirstOrDefault(item => item.Id == bundle.CharacterProfileId);
        BundleTaskComboBox.SelectedItem = (bootstrap?.TaskProfiles ?? new List<TaskProfileOption>()).FirstOrDefault(item => item.Id == bundle.TaskProfileId);
    }

    private object BuildBundlePayload()
    {
        CharacterProfileOption? character = BundleCharacterComboBox.SelectedItem as CharacterProfileOption;
        TaskProfileOption? task = BundleTaskComboBox.SelectedItem as TaskProfileOption;
        return new
        {
            name = BundleNameTextBox.Text.Trim(),
            character_profile_id = character?.Id ?? string.Empty,
            task_profile_id = task?.Id ?? string.Empty,
            description = BundleDescriptionTextBox.Text.Trim(),
            tags = ParseMultilineList(BundleTagsTextBox.Text),
            set_as_current = BundleSetCurrentCheckBox.IsChecked ?? false,
        };
    }

    private string GetModelDisplayName(string modelId) =>
        (bootstrap?.Models ?? new List<ChatModelProfile>()).FirstOrDefault(item => item.Id == modelId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(modelId) ? "-" : modelId);

    private string GetVoiceDisplayName(string voiceId) =>
        (bootstrap?.VoiceProfiles ?? new List<VoiceProfileOption>()).FirstOrDefault(item => item.Id == voiceId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(voiceId) ? "-" : voiceId);

    private string GetAvatarDisplayName(string avatarId) =>
        (bootstrap?.AvatarPresets ?? new List<AvatarPresetOption>()).FirstOrDefault(item => item.Id == avatarId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(avatarId) ? "-" : avatarId);

    private string GetCharacterDisplayName(string profileId) =>
        (bootstrap?.CharacterProfiles ?? new List<CharacterProfileOption>()).FirstOrDefault(item => item.Id == profileId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(profileId) ? "-" : profileId);

    private string GetRoleSkillDisplayName(string skillId) =>
        (bootstrap?.RoleSkills ?? new List<RoleSkillOption>()).FirstOrDefault(item => item.Id == skillId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(skillId) ? "-" : skillId);

    private string GetTaskDisplayName(string profileId) =>
        (bootstrap?.TaskProfiles ?? new List<TaskProfileOption>()).FirstOrDefault(item => item.Id == profileId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(profileId) ? "-" : profileId);

    private string GetBundleDisplayName(string bundleId) =>
        (bootstrap?.Bundles ?? new List<BundleProfileOption>()).FirstOrDefault(item => item.Id == bundleId)?.DisplayName
        ?? (string.IsNullOrWhiteSpace(bundleId) ? "-" : bundleId);

    private void RestoreSelectedSession(PanelBootstrapResponse response)
    {
        string targetThreadId = selectedSession?.ThreadId ?? response.CurrentSession?.ThreadId ?? string.Empty;
        ApplySessionSelectionByThreadId(response, targetThreadId);
        _ = LoadHistoryMessagesAsync(selectedSession);
    }

    private void ApplySessionSelectionByThreadId(PanelBootstrapResponse? response, string? threadId)
    {
        string normalizedThreadId = (threadId ?? string.Empty).Trim();
        if (response == null || string.IsNullOrWhiteSpace(normalizedThreadId))
        {
            suppressSessionSelectionChanged = true;
            try
            {
                SessionListBox.SelectedItem = null;
            }
            finally
            {
                suppressSessionSelectionChanged = false;
            }

            selectedSession = null;
            SelectedSessionPreviewTextBox.Text = string.Empty;
            return;
        }

        ConversationSessionSummary? session = response.Sessions.FirstOrDefault(item => item.ThreadId == normalizedThreadId)
            ?? response.RecentSessions.FirstOrDefault(item => item.ThreadId == normalizedThreadId);

        suppressSessionSelectionChanged = true;
        try
        {
            SessionListBox.SelectedItem = session;
        }
        finally
        {
            suppressSessionSelectionChanged = false;
        }

        selectedSession = session;
    }

    private async Task LoadHistoryMessagesAsync(ConversationSessionSummary? session)
    {
        selectedSession = session;
        if (session == null || string.IsNullOrWhiteSpace(session.ThreadId))
        {
            SelectedSessionPreviewTextBox.Text = "暂无选中的会话。";
            return;
        }

        try
        {
            ConversationHistoryResponse response = await runtimeClient.GetHistoryMessagesAsync(session.ThreadId);
            if (!response.Success)
            {
                SelectedSessionPreviewTextBox.Text = response.Error;
                return;
            }

            SelectedSessionPreviewTextBox.Text = FormatMessages(response.Messages);
        }
        catch (Exception exception)
        {
            SelectedSessionPreviewTextBox.Text = $"会话加载失败：{exception.Message}";
        }
    }

    private async Task SendPanelCommandAsync(object payload)
    {
        try
        {
            PanelBootstrapResponse response = await runtimeClient.SendPanelCommandAsync(payload);
            if (!response.Success)
            {
                StatusTextBlock.Text = response.Error;
                return;
            }

            bootstrap = response;
            ApplyBootstrap(response);
        }
        catch (Exception exception)
        {
            StatusTextBlock.Text = $"面板命令失败：{exception.Message}";
        }
    }

    private void ApplyProviderTemplate(string templateId)
    {
        ResetModelEditor();
        string normalized = (templateId ?? string.Empty).Trim().ToLowerInvariant();
        switch (normalized)
        {
            case "openai":
                ModelNameTextBox.Text = "OpenAI";
                ModelProviderTextBox.Text = "openai_compatible";
                ModelApiUrlTextBox.Text = "https://api.openai.com/v1";
                ModelIdTextBox.Text = "gpt-5.4-mini";
                break;
            case "deepseek":
                ModelNameTextBox.Text = "DeepSeek";
                ModelProviderTextBox.Text = "openai_compatible";
                ModelApiUrlTextBox.Text = "https://api.deepseek.com/v1";
                ModelIdTextBox.Text = "deepseek-chat";
                break;
            case "gemini":
                ModelNameTextBox.Text = "Gemini";
                ModelProviderTextBox.Text = "openai_compatible";
                ModelApiUrlTextBox.Text = "https://generativelanguage.googleapis.com/v1beta/openai";
                ModelIdTextBox.Text = "gemini-2.5-pro";
                break;
            case "litellm":
                ModelNameTextBox.Text = "LiteLLM Gateway";
                ModelProviderTextBox.Text = "openai_compatible";
                ModelApiUrlTextBox.Text = "http://127.0.0.1:4000/v1";
                ModelIdTextBox.Text = "chat-fast";
                break;
            case "vllm":
                ModelNameTextBox.Text = "vLLM Gateway";
                ModelProviderTextBox.Text = "openai_compatible";
                ModelApiUrlTextBox.Text = "http://127.0.0.1:8001/v1";
                ModelIdTextBox.Text = "local-coder";
                break;
            default:
                ModelNameTextBox.Text = "自定义供应商";
                break;
        }

        ProviderTemplateHintTextBlock.Text = $"已套用模板：{(string.IsNullOrWhiteSpace(ModelNameTextBox.Text) ? "自定义配置" : ModelNameTextBox.Text)}";
    }

    private string GetSelectedOverrideModelId(ComboBox comboBox) =>
        comboBox.SelectedItem is ModelChoiceOption option ? option.Id : string.Empty;

    private async Task<bool> SaveSingleSessionOverrideAsync(string scope, string modelId)
    {
        PanelBootstrapResponse response = await runtimeClient.SendPanelCommandAsync(new
        {
            command = "set_session_model_override",
            scope,
            model_id = modelId,
        });

        if (!response.Success)
        {
            StatusTextBlock.Text = response.Error;
            return false;
        }

        bootstrap = response;
        ApplyBootstrap(response);
        return true;
    }

    private async void IntegrationCenterButton_Click(object sender, RoutedEventArgs e)
    {
        SelectMainCenter("integration");
        await SendPanelCommandAsync(new { command = "open_settings", section = "integration" });
    }

    private async void StudioCenterButton_Click(object sender, RoutedEventArgs e)
    {
        SelectMainCenter("studio");
        await SendPanelCommandAsync(new { command = "open_settings", section = currentStudioTab });
    }

    private async void CharacterTabButton_Click(object sender, RoutedEventArgs e)
    {
        SelectStudioTab("character");
        await SendPanelCommandAsync(new { command = "open_settings", section = "character" });
    }

    private async void TaskTabButton_Click(object sender, RoutedEventArgs e)
    {
        SelectStudioTab("task");
        await SendPanelCommandAsync(new { command = "open_settings", section = "task" });
    }

    private async void BundleTabButton_Click(object sender, RoutedEventArgs e)
    {
        SelectStudioTab("bundle");
        await SendPanelCommandAsync(new { command = "open_settings", section = "bundle" });
    }

    private async void CompanionModeButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "set_mode", mode = "companion" });

    private async void ChatModeButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "set_mode", mode = "chat" });

    private async void CodingModeButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "set_mode", mode = "coding" });

    private async void NewConversationButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "start_new_conversation", mode = bootstrap?.CurrentMode ?? "chat" });

    private async void ReturnCurrentButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "return_to_current" });

    private async void OpenHistoryButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "open_history" });

    private async void OpenTasksButton_Click(object sender, RoutedEventArgs e) =>
        await SendPanelCommandAsync(new { command = "open_tasks" });

    private async void OpenSettingsButton_Click(object sender, RoutedEventArgs e)
    {
        string section = currentCenter == "integration" ? "integration" : currentStudioTab;
        await SendPanelCommandAsync(new { command = "open_settings", section });
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e) =>
        await RefreshBootstrapAsync();

    private async void SendIntentButton_Click(object sender, RoutedEventArgs e)
    {
        string text = IntentTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            StatusTextBlock.Text = "请输入控制意图。";
            return;
        }

        PanelBootstrapResponse response = await runtimeClient.SendControlIntentAsync(text);
        if (!response.Success)
        {
            StatusTextBlock.Text = response.Error;
            return;
        }

        bootstrap = response;
        ApplyBootstrap(response);
    }

    private async void ResumeSelectedSessionButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedSession == null)
        {
            StatusTextBlock.Text = "请先选择一个会话。";
            return;
        }

        await SendPanelCommandAsync(new { command = "resume_session", thread_id = selectedSession.ThreadId });
    }

    private async void SessionListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (suppressSessionSelectionChanged)
        {
            return;
        }

        ConversationSessionSummary? session = SessionListBox.SelectedItem as ConversationSessionSummary;
        selectedSession = session;
        await LoadHistoryMessagesAsync(session);
    }

    private void ModelsListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedModel = ModelsListBox.SelectedItem as ChatModelProfile;
        PopulateModelEditor(selectedModel);
        UpdateSelectionSummary(bootstrap);
    }

    private void ProviderTemplateButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
        {
            ApplyProviderTemplate(button.Tag?.ToString() ?? string.Empty);
        }
    }

    private void NewModelButton_Click(object sender, RoutedEventArgs e)
    {
        selectedModel = null;
        ModelsListBox.SelectedItem = null;
        ResetModelEditor();
        UpdateSelectionSummary(bootstrap);
    }

    private async void SaveModelButton_Click(object sender, RoutedEventArgs e)
    {
        ChatModelUpsertRequest request = BuildModelUpsertRequest();
        ChatModelMutationResponse response = selectedModel == null
            ? await runtimeClient.CreateChatModelAsync(request)
            : await runtimeClient.UpdateChatModelAsync(selectedModel.Id, request);

        if (response.Success && response.Model != null)
        {
            selectedModel = response.Model;
        }

        StatusTextBlock.Text = response.Success ? "供应商配置已保存。" : response.Error;
        await RefreshBootstrapAsync();
    }

    private async void TestModelButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedModel == null)
        {
            StatusTextBlock.Text = "请先选择一个供应商。";
            return;
        }

        ChatModelMutationResponse response = await runtimeClient.TestChatModelAsync(selectedModel.Id);
        StatusTextBlock.Text = response.Success
            ? (string.IsNullOrWhiteSpace(response.Message) ? "供应商连接测试成功。" : response.Message)
            : response.Error;
    }

    private void CharacterListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedCharacter = CharacterListBox.SelectedItem as CharacterProfileOption;
        PopulateCharacterEditor(selectedCharacter);
        UpdateSelectionSummary(bootstrap);
    }

    private void RoleSkillListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedRoleSkill = RoleSkillListBox.SelectedItem as RoleSkillOption;
        UpdateRoleSkillStatus(bootstrap);
        UpdateSelectionSummary(bootstrap);
    }

    private async Task ImportRoleSkillAsync(string sourcePath)
    {
        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return;
        }

        RoleSkillMutationResponse response = await runtimeClient.ImportRoleSkillAsync(
            new
            {
                source_path = sourcePath.Trim(),
                set_as_current = true,
            });

        if (response.Success && response.Skill != null)
        {
            selectedRoleSkill = response.Skill;
        }

        string statusMessage = response.Success ? "角色 Skill 已导入并设为当前。" : response.Error;
        if (response.State != null)
        {
            bootstrap = response.State;
            ApplyBootstrap(response.State);
            StatusTextBlock.Text = statusMessage;
            return;
        }

        await RefreshBootstrapAsync();
        StatusTextBlock.Text = statusMessage;
    }

    private async void ImportRoleSkillFolderButton_Click(object sender, RoutedEventArgs e)
    {
        using Forms.FolderBrowserDialog dialog = new()
        {
            Description = "选择包含 SKILL.md 的角色 Skill 文件夹",
            UseDescriptionForTitle = true,
        };

        if (dialog.ShowDialog() == Forms.DialogResult.OK)
        {
            await ImportRoleSkillAsync(dialog.SelectedPath);
        }
    }

    private async void ImportRoleSkillFileButton_Click(object sender, RoutedEventArgs e)
    {
        OpenFileDialog dialog = new()
        {
            Title = "选择角色 Skill 的 SKILL.md",
            Filter = "Skill 文件 (SKILL.md)|SKILL.md|Markdown 文件 (*.md)|*.md|所有文件 (*.*)|*.*",
            CheckFileExists = true,
        };

        if (dialog.ShowDialog(this) == true)
        {
            await ImportRoleSkillAsync(dialog.FileName);
        }
    }

    private async void ReloadRoleSkillButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedRoleSkill == null)
        {
            StatusTextBlock.Text = "请先选择一个角色 Skill。";
            return;
        }

        RoleSkillMutationResponse response = await runtimeClient.ReloadRoleSkillAsync(selectedRoleSkill.Id);
        if (response.Success && response.Skill != null)
        {
            selectedRoleSkill = response.Skill;
        }

        await RefreshBootstrapAsync();
        StatusTextBlock.Text = response.Success ? "角色 Skill 已重新加载。" : response.Error;
    }

    private async void BindRoleSkillButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedCharacter == null)
        {
            StatusTextBlock.Text = "请先选择一个人物。";
            return;
        }
        if (selectedRoleSkill == null)
        {
            StatusTextBlock.Text = "请先选择一个角色 Skill。";
            return;
        }

        RoleSkillMutationResponse response = await runtimeClient.ApplyRoleSkillAsync(
            selectedRoleSkill.Id,
            new
            {
                bind_to_character_id = selectedCharacter.Id,
                set_as_current_character = false,
            });

        string statusMessage = response.Success ? "角色 Skill 已绑定到人物并设为当前。" : response.Error;
        if (response.State != null)
        {
            bootstrap = response.State;
            ApplyBootstrap(response.State);
            StatusTextBlock.Text = statusMessage;
            return;
        }

        await RefreshBootstrapAsync();
        StatusTextBlock.Text = statusMessage;
    }

    private async void ApplyRoleSkillButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedRoleSkill == null)
        {
            StatusTextBlock.Text = "请先选择一个角色 Skill。";
            return;
        }

        RoleSkillMutationResponse response = await runtimeClient.ApplyRoleSkillAsync(
            selectedRoleSkill.Id,
            new
            {
                set_as_current_character = false,
            });

        string statusMessage = response.Success ? "角色 Skill 已设为当前。" : response.Error;
        if (response.State != null)
        {
            bootstrap = response.State;
            ApplyBootstrap(response.State);
            StatusTextBlock.Text = statusMessage;
            return;
        }

        await RefreshBootstrapAsync();
        StatusTextBlock.Text = statusMessage;
    }

    private void NewCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        selectedCharacter = null;
        CharacterListBox.SelectedItem = null;
        ResetCharacterEditor();
        UpdateSelectionSummary(bootstrap);
    }

    private async void SaveCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        object payload = BuildCharacterPayload();
        CharacterProfileMutationResponse response = selectedCharacter == null
            ? await runtimeClient.CreateCharacterProfileAsync(payload)
            : await runtimeClient.UpdateCharacterProfileAsync(selectedCharacter.Id, payload);

        if (response.Success && response.Profile != null)
        {
            selectedCharacter = response.Profile;
        }

        StatusTextBlock.Text = response.Success ? "人物配置已保存。" : response.Error;
        await RefreshBootstrapAsync();
    }

    private async void ApplyCharacterButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedCharacter == null)
        {
            StatusTextBlock.Text = "请先选择一个人物。";
            return;
        }

        await SendPanelCommandAsync(new { command = "set_current_character", character_profile_id = selectedCharacter.Id });
    }

    private void TaskProfileListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedTask = TaskProfileListBox.SelectedItem as TaskProfileOption;
        PopulateTaskEditor(selectedTask);
        UpdateSelectionSummary(bootstrap);
    }

    private void NewTaskButton_Click(object sender, RoutedEventArgs e)
    {
        selectedTask = null;
        TaskProfileListBox.SelectedItem = null;
        ResetTaskEditor();
        UpdateSelectionSummary(bootstrap);
    }

    private async void SaveTaskButton_Click(object sender, RoutedEventArgs e)
    {
        object payload = BuildTaskPayload();
        TaskProfileMutationResponse response = selectedTask == null
            ? await runtimeClient.CreateTaskProfileAsync(payload)
            : await runtimeClient.UpdateTaskProfileAsync(selectedTask.Id, payload);

        if (response.Success && response.Profile != null)
        {
            selectedTask = response.Profile;
        }

        StatusTextBlock.Text = response.Success ? "任务配置已保存。" : response.Error;
        await RefreshBootstrapAsync();
    }

    private async void ApplyTaskButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedTask == null)
        {
            StatusTextBlock.Text = "请先选择一个任务。";
            return;
        }

        await SendPanelCommandAsync(new { command = "set_current_task_profile", task_profile_id = selectedTask.Id });
    }

    private async void SaveSessionOverridesButton_Click(object sender, RoutedEventArgs e)
    {
        if (!await SaveSingleSessionOverrideAsync("chat", GetSelectedOverrideModelId(SessionChatOverrideComboBox)))
        {
            return;
        }

        if (!await SaveSingleSessionOverrideAsync("agent", GetSelectedOverrideModelId(SessionAgentOverrideComboBox)))
        {
            return;
        }

        if (!await SaveSingleSessionOverrideAsync("coding", GetSelectedOverrideModelId(SessionCodingOverrideComboBox)))
        {
            return;
        }

        StatusTextBlock.Text = "当前会话模型覆盖已保存。";
    }

    private async void ClearSessionOverridesButton_Click(object sender, RoutedEventArgs e)
    {
        SessionChatOverrideComboBox.SelectedIndex = 0;
        SessionAgentOverrideComboBox.SelectedIndex = 0;
        SessionCodingOverrideComboBox.SelectedIndex = 0;

        if (!await SaveSingleSessionOverrideAsync("chat", string.Empty))
        {
            return;
        }

        if (!await SaveSingleSessionOverrideAsync("agent", string.Empty))
        {
            return;
        }

        if (!await SaveSingleSessionOverrideAsync("coding", string.Empty))
        {
            return;
        }

        StatusTextBlock.Text = "当前会话模型覆盖已清空。";
    }

    private void BundleListBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        selectedBundle = BundleListBox.SelectedItem as BundleProfileOption;
        PopulateBundleEditor(selectedBundle);
        UpdateSelectionSummary(bootstrap);
    }

    private void NewBundleButton_Click(object sender, RoutedEventArgs e)
    {
        selectedBundle = null;
        BundleListBox.SelectedItem = null;
        ResetBundleEditor();
        UpdateSelectionSummary(bootstrap);
    }

    private async void SaveBundleButton_Click(object sender, RoutedEventArgs e)
    {
        object payload = BuildBundlePayload();
        BundleProfileMutationResponse response = selectedBundle == null
            ? await runtimeClient.CreateBundleProfileAsync(payload)
            : await runtimeClient.UpdateBundleProfileAsync(selectedBundle.Id, payload);

        if (response.Success && response.Bundle != null)
        {
            selectedBundle = response.Bundle;
        }

        StatusTextBlock.Text = response.Success ? "配套包已保存。" : response.Error;
        await RefreshBootstrapAsync();
    }

    private async void ApplyBundleButton_Click(object sender, RoutedEventArgs e)
    {
        if (selectedBundle == null)
        {
            StatusTextBlock.Text = "请先选择一个配套包。";
            return;
        }

        BundleProfileMutationResponse response = await runtimeClient.ApplyBundleProfileAsync(selectedBundle.Id);
        if (!response.Success)
        {
            StatusTextBlock.Text = response.Error;
            return;
        }

        StatusTextBlock.Text = "配套包已应用。";
        if (response.State != null)
        {
            bootstrap = response.State;
            ApplyBootstrap(response.State);
            return;
        }

        await RefreshBootstrapAsync();
    }

    private sealed class ModelChoiceOption
    {
        public ModelChoiceOption(string id, string displayName)
        {
            Id = id;
            DisplayName = displayName;
        }

        public string Id { get; }

        public string DisplayName { get; }
    }
}
