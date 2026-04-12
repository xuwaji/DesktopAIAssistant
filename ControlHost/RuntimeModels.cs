using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DesktopAIAssistant.ControlHost;

public sealed class PanelBootstrapResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("handled")] public bool Handled { get; set; }
    [JsonPropertyName("command")] public string Command { get; set; } = string.Empty;
    [JsonPropertyName("reason")] public string Reason { get; set; } = string.Empty;
    [JsonPropertyName("active_thread_id")] public string ActiveThreadId { get; set; } = string.Empty;
    [JsonPropertyName("current_mode")] public string CurrentMode { get; set; } = "chat";
    [JsonPropertyName("current_avatar_preset_id")] public string CurrentAvatarPresetId { get; set; } = string.Empty;
    [JsonPropertyName("current_character_profile_id")] public string CurrentCharacterProfileId { get; set; } = string.Empty;
    [JsonPropertyName("current_role_skill_id")] public string CurrentRoleSkillId { get; set; } = string.Empty;
    [JsonPropertyName("current_task_profile_id")] public string CurrentTaskProfileId { get; set; } = string.Empty;
    [JsonPropertyName("current_bundle_id")] public string CurrentBundleId { get; set; } = string.Empty;
    [JsonPropertyName("current_voice_profile_id")] public string CurrentVoiceProfileId { get; set; } = string.Empty;
    [JsonPropertyName("active_panel")] public string ActivePanel { get; set; } = "conversation";
    [JsonPropertyName("selected_settings_section")] public string SelectedSettingsSection { get; set; } = string.Empty;
    [JsonPropertyName("expanded_task_id")] public string ExpandedTaskId { get; set; } = string.Empty;
    [JsonPropertyName("default_model_id")] public string DefaultModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_model_name")] public string DefaultModelName { get; set; } = string.Empty;
    [JsonPropertyName("default_agent_model_id")] public string DefaultAgentModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_agent_model_name")] public string DefaultAgentModelName { get; set; } = string.Empty;
    [JsonPropertyName("default_coding_model_id")] public string DefaultCodingModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_coding_model_name")] public string DefaultCodingModelName { get; set; } = string.Empty;
    [JsonPropertyName("current_session")] public ConversationSessionSummary? CurrentSession { get; set; }
    [JsonPropertyName("sessions")] public List<ConversationSessionSummary> Sessions { get; set; } = new();
    [JsonPropertyName("recent_sessions")] public List<ConversationSessionSummary> RecentSessions { get; set; } = new();
    [JsonPropertyName("current_messages")] public List<ConversationHistoryMessage> CurrentMessages { get; set; } = new();
    [JsonPropertyName("models")] public List<ChatModelProfile> Models { get; set; } = new();
    [JsonPropertyName("avatar_presets")] public List<AvatarPresetOption> AvatarPresets { get; set; } = new();
    [JsonPropertyName("voice_profiles")] public List<VoiceProfileOption> VoiceProfiles { get; set; } = new();
    [JsonPropertyName("character_profiles")] public List<CharacterProfileOption> CharacterProfiles { get; set; } = new();
    [JsonPropertyName("role_skills")] public List<RoleSkillOption> RoleSkills { get; set; } = new();
    [JsonPropertyName("task_profiles")] public List<TaskProfileOption> TaskProfiles { get; set; } = new();
    [JsonPropertyName("bundles")] public List<BundleProfileOption> Bundles { get; set; } = new();
    [JsonPropertyName("routing")] public RoutingState Routing { get; set; } = new();
    [JsonPropertyName("session_model_overrides")] public Dictionary<string, string> SessionModelOverrides { get; set; } = new();
    [JsonPropertyName("executor_devices")] public List<ExecutorDeviceInfo> ExecutorDevices { get; set; } = new();
    [JsonPropertyName("integration_status")] public IntegrationStatus IntegrationStatus { get; set; } = new();
    [JsonPropertyName("applied_avatar_preset")] public AvatarPresetOption? AppliedAvatarPreset { get; set; }
    [JsonPropertyName("applied_character_profile")] public CharacterProfileOption? AppliedCharacterProfile { get; set; }
    [JsonPropertyName("applied_role_skill")] public RoleSkillOption? AppliedRoleSkill { get; set; }
    [JsonPropertyName("applied_task_profile")] public TaskProfileOption? AppliedTaskProfile { get; set; }
    [JsonPropertyName("applied_bundle")] public BundleProfileOption? AppliedBundle { get; set; }
    [JsonPropertyName("tts_runtime")] public JsonElement TtsRuntime { get; set; }
    [JsonPropertyName("runtime")] public JsonElement Runtime { get; set; }
}

public sealed class ConversationHistoryResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("thread_id")] public string ThreadId { get; set; } = string.Empty;
    [JsonPropertyName("messages")] public List<ConversationHistoryMessage> Messages { get; set; } = new();
}

public sealed class ConversationSessionSummary
{
    [JsonPropertyName("thread_id")] public string ThreadId { get; set; } = string.Empty;
    [JsonPropertyName("display_title")] public string DisplayTitle { get; set; } = string.Empty;
    [JsonPropertyName("last_message_preview")] public string LastMessagePreview { get; set; } = string.Empty;
    [JsonPropertyName("mode")] public string Mode { get; set; } = "chat";
    [JsonPropertyName("is_current")] public bool IsCurrent { get; set; }
    [JsonPropertyName("avatar_preset_id")] public string AvatarPresetId { get; set; } = string.Empty;
    [JsonPropertyName("character_profile_id")] public string CharacterProfileId { get; set; } = string.Empty;
    [JsonPropertyName("task_profile_id")] public string TaskProfileId { get; set; } = string.Empty;
    [JsonPropertyName("bundle_id")] public string BundleId { get; set; } = string.Empty;
    [JsonPropertyName("voice_profile_id")] public string VoiceProfileId { get; set; } = string.Empty;
    [JsonPropertyName("session_model_overrides")] public Dictionary<string, string> SessionModelOverrides { get; set; } = new();

    public string ListTitle =>
        !string.IsNullOrWhiteSpace(DisplayTitle)
            ? DisplayTitle
            : !string.IsNullOrWhiteSpace(LastMessagePreview)
                ? LastMessagePreview
                : ThreadId;
}

public sealed class ConversationHistoryMessage
{
    [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
    [JsonPropertyName("content")] public string Content { get; set; } = string.Empty;
    [JsonPropertyName("created_at")] public string CreatedAt { get; set; } = string.Empty;
}

public sealed class ChatModelCatalogResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("models")] public List<ChatModelProfile> Models { get; set; } = new();
    [JsonPropertyName("default_model_id")] public string DefaultModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_agent_model_id")] public string DefaultAgentModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_coding_model_id")] public string DefaultCodingModelId { get; set; } = string.Empty;
    [JsonPropertyName("routing")] public RoutingState Routing { get; set; } = new();
}

public sealed class ChatModelProfile
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = string.Empty;
    [JsonPropertyName("api_url")] public string ApiUrl { get; set; } = string.Empty;
    [JsonPropertyName("api_key")] public string ApiKey { get; set; } = string.Empty;
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("is_default")] public bool IsDefault { get; set; }
    [JsonPropertyName("is_agent_default")] public bool IsAgentDefault { get; set; }
    [JsonPropertyName("temperature")] public double Temperature { get; set; } = 0.25d;
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; } = 640;
    [JsonPropertyName("role_scope")] public string RoleScope { get; set; } = string.Empty;

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(Name)
            ? Name
            : !string.IsNullOrWhiteSpace(Model)
                ? Model
                : Id;
}

public sealed class ChatModelMutationResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("message")] public string Message { get; set; } = string.Empty;
    [JsonPropertyName("model")] public ChatModelProfile? Model { get; set; }
}

public sealed class ChatModelUpsertRequest
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("provider")] public string Provider { get; set; } = "openai_compatible";
    [JsonPropertyName("api_url")] public string ApiUrl { get; set; } = string.Empty;
    [JsonPropertyName("api_key")] public string ApiKey { get; set; } = string.Empty;
    [JsonPropertyName("model")] public string Model { get; set; } = string.Empty;
    [JsonPropertyName("enabled")] public bool Enabled { get; set; } = true;
    [JsonPropertyName("temperature")] public double Temperature { get; set; } = 0.25d;
    [JsonPropertyName("max_tokens")] public int MaxTokens { get; set; } = 640;
    [JsonPropertyName("set_as_default")] public bool SetAsDefault { get; set; }
    [JsonPropertyName("set_as_agent_default")] public bool SetAsAgentDefault { get; set; }
}

public sealed class AvatarPresetApplyResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("state")] public PanelBootstrapResponse? State { get; set; }
}

public sealed class AvatarPresetOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("tts_voice")] public string TtsVoice { get; set; } = string.Empty;
    [JsonPropertyName("chat_model_id")] public string ChatModelId { get; set; } = string.Empty;
    [JsonPropertyName("agent_model_id")] public string AgentModelId { get; set; } = string.Empty;
    [JsonPropertyName("material_tint")] public string MaterialTint { get; set; } = string.Empty;
    [JsonPropertyName("accent_color")] public string AccentColor { get; set; } = string.Empty;
    [JsonPropertyName("bubble_background")] public string BubbleBackground { get; set; } = string.Empty;

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Id;
}

public sealed class VoiceProfileOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("output_format")] public string OutputFormat { get; set; } = string.Empty;
    [JsonPropertyName("model_id")] public string ModelId { get; set; } = string.Empty;
    [JsonPropertyName("speaker_id")] public string SpeakerId { get; set; } = string.Empty;
    [JsonPropertyName("emotion")] public string Emotion { get; set; } = string.Empty;
    [JsonPropertyName("speed")] public double? Speed { get; set; }

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Id;
}

public sealed class CharacterProfileOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("identity_prompt")] public string IdentityPrompt { get; set; } = string.Empty;
    [JsonPropertyName("relationship_prompt")] public string RelationshipPrompt { get; set; } = string.Empty;
    [JsonPropertyName("speech_style_rules")] public List<string> SpeechStyleRules { get; set; } = new();
    [JsonPropertyName("forbidden_patterns")] public List<string> ForbiddenPatterns { get; set; } = new();
    [JsonPropertyName("example_dialogues")] public List<string> ExampleDialogues { get; set; } = new();
    [JsonPropertyName("voice_profile_id")] public string VoiceProfileId { get; set; } = string.Empty;
    [JsonPropertyName("avatar_preset_id")] public string AvatarPresetId { get; set; } = string.Empty;
    [JsonPropertyName("role_skill_id")] public string RoleSkillId { get; set; } = string.Empty;

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Id;
}

public sealed class RoleSkillOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("display_name")] public string DisplayNameValue { get; set; } = string.Empty;
    [JsonPropertyName("installed_path")] public string InstalledPath { get; set; } = string.Empty;
    [JsonPropertyName("entry_file")] public string EntryFile { get; set; } = string.Empty;
    [JsonPropertyName("validation_status")] public string ValidationStatus { get; set; } = string.Empty;
    [JsonPropertyName("validation_message")] public string ValidationMessage { get; set; } = string.Empty;
    [JsonPropertyName("last_loaded_at")] public string LastLoadedAt { get; set; } = string.Empty;

    public string DisplayName =>
        !string.IsNullOrWhiteSpace(DisplayNameValue)
            ? DisplayNameValue
            : !string.IsNullOrWhiteSpace(Name)
                ? Name
                : Id;
}

public sealed class TaskProfileOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("default_chat_model_id")] public string DefaultChatModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_agent_model_id")] public string DefaultAgentModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_coding_model_id")] public string DefaultCodingModelId { get; set; } = string.Empty;
    [JsonPropertyName("routing_overrides")] public Dictionary<string, string> RoutingOverrides { get; set; } = new();
    [JsonPropertyName("tool_policy")] public string ToolPolicy { get; set; } = string.Empty;

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Id;
}

public sealed class BundleProfileOption
{
    [JsonPropertyName("id")] public string Id { get; set; } = string.Empty;
    [JsonPropertyName("name")] public string Name { get; set; } = string.Empty;
    [JsonPropertyName("character_profile_id")] public string CharacterProfileId { get; set; } = string.Empty;
    [JsonPropertyName("task_profile_id")] public string TaskProfileId { get; set; } = string.Empty;
    [JsonPropertyName("description")] public string Description { get; set; } = string.Empty;
    [JsonPropertyName("tags")] public List<string> Tags { get; set; } = new();

    public string DisplayName => !string.IsNullOrWhiteSpace(Name) ? Name : Id;
}

public sealed class RoutingState
{
    [JsonPropertyName("current_task_profile_id")] public string CurrentTaskProfileId { get; set; } = string.Empty;
    [JsonPropertyName("current_bundle_id")] public string CurrentBundleId { get; set; } = string.Empty;
    [JsonPropertyName("default_chat_model_id")] public string DefaultChatModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_agent_model_id")] public string DefaultAgentModelId { get; set; } = string.Empty;
    [JsonPropertyName("default_coding_model_id")] public string DefaultCodingModelId { get; set; } = string.Empty;
    [JsonPropertyName("routing_overrides")] public Dictionary<string, string> RoutingOverrides { get; set; } = new();
    [JsonPropertyName("session_model_overrides")] public Dictionary<string, string> SessionModelOverrides { get; set; } = new();
    [JsonPropertyName("tool_policy")] public string ToolPolicy { get; set; } = string.Empty;
    [JsonPropertyName("tts_provider")] public string TtsProvider { get; set; } = string.Empty;
    [JsonPropertyName("current_voice_profile_id")] public string CurrentVoiceProfileId { get; set; } = string.Empty;
}

public sealed class ExecutorDeviceInfo
{
    [JsonPropertyName("device_id")] public string DeviceId { get; set; } = string.Empty;
    [JsonPropertyName("display_name")] public string DisplayName { get; set; } = string.Empty;
    [JsonPropertyName("platform")] public string Platform { get; set; } = string.Empty;
    [JsonPropertyName("status")] public string Status { get; set; } = string.Empty;
}

public sealed class IntegrationStatus
{
    [JsonPropertyName("tts_provider")] public string TtsProvider { get; set; } = string.Empty;
    [JsonPropertyName("stt_provider")] public string SttProvider { get; set; } = string.Empty;
    [JsonPropertyName("chat_model_count")] public int ChatModelCount { get; set; }
    [JsonPropertyName("executor_enabled")] public bool ExecutorEnabled { get; set; }
    [JsonPropertyName("executor_default_device_id")] public string ExecutorDefaultDeviceId { get; set; } = string.Empty;
}

public sealed class CharacterProfileListResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("current_character_profile_id")] public string CurrentCharacterProfileId { get; set; } = string.Empty;
    [JsonPropertyName("profiles")] public List<CharacterProfileOption> Profiles { get; set; } = new();
}

public sealed class RoleSkillListResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("current_role_skill_id")] public string CurrentRoleSkillId { get; set; } = string.Empty;
    [JsonPropertyName("skills")] public List<RoleSkillOption> Skills { get; set; } = new();
    [JsonPropertyName("applied_role_skill")] public RoleSkillOption? AppliedRoleSkill { get; set; }
}

public sealed class RoleSkillMutationResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("skill")] public RoleSkillOption? Skill { get; set; }
    [JsonPropertyName("current_role_skill_id")] public string CurrentRoleSkillId { get; set; } = string.Empty;
    [JsonPropertyName("skills")] public List<RoleSkillOption> Skills { get; set; } = new();
    [JsonPropertyName("state")] public PanelBootstrapResponse? State { get; set; }
}

public sealed class CharacterProfileMutationResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("profile")] public CharacterProfileOption? Profile { get; set; }
}

public sealed class TaskProfileListResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("current_task_profile_id")] public string CurrentTaskProfileId { get; set; } = string.Empty;
    [JsonPropertyName("profiles")] public List<TaskProfileOption> Profiles { get; set; } = new();
}

public sealed class TaskProfileMutationResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("profile")] public TaskProfileOption? Profile { get; set; }
}

public sealed class BundleProfileListResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("current_bundle_id")] public string CurrentBundleId { get; set; } = string.Empty;
    [JsonPropertyName("bundles")] public List<BundleProfileOption> Bundles { get; set; } = new();
}

public sealed class BundleProfileMutationResponse
{
    [JsonPropertyName("success")] public bool Success { get; set; }
    [JsonPropertyName("error")] public string Error { get; set; } = string.Empty;
    [JsonPropertyName("bundle")] public BundleProfileOption? Bundle { get; set; }
    [JsonPropertyName("state")] public PanelBootstrapResponse? State { get; set; }
}
