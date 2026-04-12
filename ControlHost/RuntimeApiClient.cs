using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.Tasks;

namespace DesktopAIAssistant.ControlHost;

public sealed class RuntimeConnectionSettings
{
    public string BaseUrl { get; init; } = "http://127.0.0.1:8000/";

    public string AuthToken { get; init; } = string.Empty;

    public string AuthHeader { get; init; } = "Authorization";

    public string AuthScheme { get; init; } = "Bearer";

    public string Source { get; init; } = "default";

    public string DisplayLabel =>
        string.IsNullOrWhiteSpace(AuthToken)
            ? $"{BaseUrl} ({Source})"
            : $"{BaseUrl} ({Source}, auth={AuthHeader})";

    public static RuntimeConnectionSettings Resolve(IReadOnlyDictionary<string, string>? launchArgs = null)
    {
        if (TryResolveFromLaunchArgs(launchArgs, out RuntimeConnectionSettings? fromArgs))
        {
            return fromArgs;
        }

        if (TryResolveFromEnvironment(out RuntimeConnectionSettings? fromEnvironment))
        {
            return fromEnvironment;
        }

        if (TryResolveFromConfigFile(launchArgs, out RuntimeConnectionSettings? fromConfig))
        {
            return fromConfig;
        }

        return new RuntimeConnectionSettings();
    }

    private static bool TryResolveFromLaunchArgs(IReadOnlyDictionary<string, string>? launchArgs, out RuntimeConnectionSettings? settings)
    {
        settings = null;
        if (launchArgs == null)
        {
            return false;
        }

        string baseUrl = ReadLaunchValue(launchArgs, "base-url", "baseUrl", "backend-url", "backendUrl", "runtime-url", "runtimeUrl");
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        settings = Build(
            baseUrl,
            ReadLaunchValue(launchArgs, "auth-token", "authToken", "token"),
            ReadLaunchValue(launchArgs, "auth-header", "authHeader"),
            ReadLaunchValue(launchArgs, "auth-scheme", "authScheme"),
            "launch-args");
        return true;
    }

    private static bool TryResolveFromEnvironment(out RuntimeConnectionSettings? settings)
    {
        settings = null;
        string baseUrl =
            ReadEnvironmentValue("DESKTOP_AI_CONTROLHOST_BASE_URL")
            ?? ReadEnvironmentValue("DESKTOP_AI_RUNTIME_BASE_URL")
            ?? ReadEnvironmentValue("DESKTOP_AI_BACKEND_URL")
            ?? string.Empty;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return false;
        }

        settings = Build(
            baseUrl,
            ReadEnvironmentValue("DESKTOP_AI_CONTROLHOST_AUTH_TOKEN") ?? ReadEnvironmentValue("DESKTOP_AI_RUNTIME_AUTH_TOKEN") ?? string.Empty,
            ReadEnvironmentValue("DESKTOP_AI_CONTROLHOST_AUTH_HEADER") ?? string.Empty,
            ReadEnvironmentValue("DESKTOP_AI_CONTROLHOST_AUTH_SCHEME") ?? string.Empty,
            "environment");
        return true;
    }

    private static bool TryResolveFromConfigFile(IReadOnlyDictionary<string, string>? launchArgs, out RuntimeConnectionSettings? settings)
    {
        settings = null;
        foreach (string path in GetConfigPathCandidates(launchArgs))
        {
            try
            {
                if (!File.Exists(path))
                {
                    continue;
                }

                RuntimeClientFileSettings? payload = JsonSerializer.Deserialize<RuntimeClientFileSettings>(File.ReadAllText(path));
                if (payload == null || string.IsNullOrWhiteSpace(payload.BaseUrl))
                {
                    continue;
                }

                settings = Build(payload.BaseUrl, payload.AuthToken, payload.AuthHeader, payload.AuthScheme, path);
                return true;
            }
            catch
            {
                // Ignore malformed local config files and continue to the next candidate.
            }
        }

        return false;
    }

    private static RuntimeConnectionSettings Build(string baseUrl, string? authToken, string? authHeader, string? authScheme, string source)
    {
        string normalizedBaseUrl = NormalizeBaseUrl(baseUrl);
        string normalizedHeader = string.IsNullOrWhiteSpace(authHeader) ? "Authorization" : authHeader.Trim();
        string normalizedScheme = string.IsNullOrWhiteSpace(authScheme) ? "Bearer" : authScheme.Trim();
        return new RuntimeConnectionSettings
        {
            BaseUrl = normalizedBaseUrl,
            AuthToken = (authToken ?? string.Empty).Trim(),
            AuthHeader = normalizedHeader,
            AuthScheme = normalizedScheme,
            Source = source,
        };
    }

    private static string NormalizeBaseUrl(string value)
    {
        string normalized = (value ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(normalized))
        {
            return "http://127.0.0.1:8000/";
        }

        normalized = normalized.TrimEnd('/');
        return $"{normalized}/";
    }

    private static IEnumerable<string> GetConfigPathCandidates(IReadOnlyDictionary<string, string>? launchArgs)
    {
        if (launchArgs != null)
        {
            string explicitConfig = ReadLaunchValue(launchArgs, "config", "config-path", "configPath");
            if (!string.IsNullOrWhiteSpace(explicitConfig))
            {
                yield return Path.GetFullPath(explicitConfig);
            }
        }

        string appBase = AppContext.BaseDirectory;
        string currentDirectory = Directory.GetCurrentDirectory();
        yield return Path.Combine(appBase, "runtime_client.json");
        yield return Path.Combine(appBase, "ControlHost", "runtime_client.json");
        yield return Path.Combine(currentDirectory, "runtime_client.json");
        yield return Path.Combine(currentDirectory, "ControlHost", "runtime_client.json");
    }

    private static string ReadLaunchValue(IReadOnlyDictionary<string, string> launchArgs, params string[] keys)
    {
        foreach (string key in keys)
        {
            if (launchArgs.TryGetValue(key, out string? value) && !string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return string.Empty;
    }

    private static string? ReadEnvironmentValue(string key)
    {
        string? value = Environment.GetEnvironmentVariable(key);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private sealed class RuntimeClientFileSettings
    {
        [JsonPropertyName("base_url")] public string BaseUrl { get; set; } = string.Empty;

        [JsonPropertyName("auth_token")] public string AuthToken { get; set; } = string.Empty;

        [JsonPropertyName("auth_header")] public string AuthHeader { get; set; } = string.Empty;

        [JsonPropertyName("auth_scheme")] public string AuthScheme { get; set; } = string.Empty;
    }
}

public sealed class RuntimeApiClient : IDisposable
{
    private readonly HttpClient httpClient;
    private readonly JsonSerializerOptions jsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public RuntimeConnectionSettings Settings { get; }

    public RuntimeApiClient(RuntimeConnectionSettings? settings = null)
    {
        Settings = settings ?? new RuntimeConnectionSettings();
        httpClient = new HttpClient
        {
            BaseAddress = new Uri(Settings.BaseUrl, UriKind.Absolute),
            Timeout = TimeSpan.FromSeconds(20),
        };
    }

    public Task<PanelBootstrapResponse> GetPanelBootstrapAsync() =>
        GetAsync<PanelBootstrapResponse>("panel/bootstrap");

    public Task<ConversationHistoryResponse> GetHistoryMessagesAsync(string threadId) =>
        GetAsync<ConversationHistoryResponse>($"history/messages?thread_id={Uri.EscapeDataString(threadId)}&limit=0");

    public Task<PanelBootstrapResponse> SendPanelCommandAsync(object payload) =>
        SendAsync<PanelBootstrapResponse>(HttpMethod.Post, "panel/commands", payload);

    public Task<PanelBootstrapResponse> SendControlIntentAsync(string text) =>
        SendAsync<PanelBootstrapResponse>(HttpMethod.Post, "control/intent", new { text });

    public Task<ChatModelCatalogResponse> GetChatModelsAsync() =>
        GetAsync<ChatModelCatalogResponse>("chat_models");

    public Task<ChatModelMutationResponse> CreateChatModelAsync(ChatModelUpsertRequest payload) =>
        SendAsync<ChatModelMutationResponse>(HttpMethod.Post, "chat_models", payload);

    public Task<ChatModelMutationResponse> UpdateChatModelAsync(string profileId, ChatModelUpsertRequest payload) =>
        SendAsync<ChatModelMutationResponse>(HttpMethod.Patch, $"chat_models/{Uri.EscapeDataString(profileId)}", payload);

    public Task<ChatModelMutationResponse> TestChatModelAsync(string profileId) =>
        SendAsync<ChatModelMutationResponse>(HttpMethod.Post, $"chat_models/{Uri.EscapeDataString(profileId)}/test", new { });

    public Task<AvatarPresetApplyResponse> ApplyAvatarPresetAsync(string presetId) =>
        SendAsync<AvatarPresetApplyResponse>(HttpMethod.Post, $"avatar/presets/{Uri.EscapeDataString(presetId)}/apply", new { });

    public Task<CharacterProfileMutationResponse> CreateCharacterProfileAsync(object payload) =>
        SendAsync<CharacterProfileMutationResponse>(HttpMethod.Post, "character/profiles", payload);

    public Task<CharacterProfileMutationResponse> UpdateCharacterProfileAsync(string profileId, object payload) =>
        SendAsync<CharacterProfileMutationResponse>(HttpMethod.Patch, $"character/profiles/{Uri.EscapeDataString(profileId)}", payload);

    public Task<CharacterProfileListResponse> GetCharacterProfilesAsync() =>
        GetAsync<CharacterProfileListResponse>("character/profiles");

    public Task<RoleSkillListResponse> GetRoleSkillsAsync() =>
        GetAsync<RoleSkillListResponse>("role/skills");

    public Task<RoleSkillMutationResponse> ImportRoleSkillAsync(object payload) =>
        SendAsync<RoleSkillMutationResponse>(HttpMethod.Post, "role/skills/import", payload);

    public Task<RoleSkillMutationResponse> ApplyRoleSkillAsync(string skillId, object payload) =>
        SendAsync<RoleSkillMutationResponse>(HttpMethod.Post, $"role/skills/{Uri.EscapeDataString(skillId)}/apply", payload);

    public Task<RoleSkillMutationResponse> ReloadRoleSkillAsync(string skillId) =>
        SendAsync<RoleSkillMutationResponse>(HttpMethod.Post, $"role/skills/{Uri.EscapeDataString(skillId)}/reload", new { });

    public Task<TaskProfileMutationResponse> CreateTaskProfileAsync(object payload) =>
        SendAsync<TaskProfileMutationResponse>(HttpMethod.Post, "task/profiles", payload);

    public Task<TaskProfileMutationResponse> UpdateTaskProfileAsync(string profileId, object payload) =>
        SendAsync<TaskProfileMutationResponse>(HttpMethod.Patch, $"task/profiles/{Uri.EscapeDataString(profileId)}", payload);

    public Task<TaskProfileListResponse> GetTaskProfilesAsync() =>
        GetAsync<TaskProfileListResponse>("task/profiles");

    public Task<BundleProfileMutationResponse> CreateBundleProfileAsync(object payload) =>
        SendAsync<BundleProfileMutationResponse>(HttpMethod.Post, "bundles", payload);

    public Task<BundleProfileMutationResponse> UpdateBundleProfileAsync(string bundleId, object payload) =>
        SendAsync<BundleProfileMutationResponse>(HttpMethod.Patch, $"bundles/{Uri.EscapeDataString(bundleId)}", payload);

    public Task<BundleProfileMutationResponse> ApplyBundleProfileAsync(string bundleId) =>
        SendAsync<BundleProfileMutationResponse>(HttpMethod.Post, $"bundles/{Uri.EscapeDataString(bundleId)}/apply", new { });

    public Task<BundleProfileListResponse> GetBundleProfilesAsync() =>
        GetAsync<BundleProfileListResponse>("bundles");

    private async Task<T> GetAsync<T>(string route) where T : new()
    {
        using HttpRequestMessage request = BuildRequest(HttpMethod.Get, route);
        using HttpResponseMessage response = await httpClient.SendAsync(request);
        string raw = await response.Content.ReadAsStringAsync();
        return DeserializeResponse<T>(response, raw);
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string route, object payload) where T : new()
    {
        using HttpRequestMessage request = BuildRequest(method, route);
        request.Content = new StringContent(JsonSerializer.Serialize(payload, jsonOptions), Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await httpClient.SendAsync(request);
        string raw = await response.Content.ReadAsStringAsync();
        return DeserializeResponse<T>(response, raw);
    }

    private HttpRequestMessage BuildRequest(HttpMethod method, string route)
    {
        HttpRequestMessage request = new(method, route);
        if (!string.IsNullOrWhiteSpace(Settings.AuthToken))
        {
            string header = string.IsNullOrWhiteSpace(Settings.AuthHeader) ? "Authorization" : Settings.AuthHeader;
            string scheme = string.IsNullOrWhiteSpace(Settings.AuthScheme) ? "Bearer" : Settings.AuthScheme;
            string tokenValue = string.Equals(header, "Authorization", StringComparison.OrdinalIgnoreCase)
                ? $"{scheme} {Settings.AuthToken}".Trim()
                : (string.IsNullOrWhiteSpace(scheme) ? Settings.AuthToken : $"{scheme} {Settings.AuthToken}").Trim();
            request.Headers.TryAddWithoutValidation(header, tokenValue);
        }

        return request;
    }

    private T DeserializeResponse<T>(HttpResponseMessage response, string raw) where T : new()
    {
        T? parsed = string.IsNullOrWhiteSpace(raw)
            ? new T()
            : JsonSerializer.Deserialize<T>(raw, jsonOptions);
        parsed ??= new T();

        if (response.IsSuccessStatusCode)
        {
            return parsed;
        }

        switch (parsed)
        {
            case PanelBootstrapResponse panel:
                panel.Success = false;
                panel.Error = string.IsNullOrWhiteSpace(panel.Error) ? raw : panel.Error;
                break;
            case ConversationHistoryResponse history:
                history.Success = false;
                history.Error = string.IsNullOrWhiteSpace(history.Error) ? raw : history.Error;
                break;
            case ChatModelCatalogResponse catalog:
                catalog.Success = false;
                catalog.Error = string.IsNullOrWhiteSpace(catalog.Error) ? raw : catalog.Error;
                break;
            case ChatModelMutationResponse mutation:
                mutation.Success = false;
                mutation.Error = string.IsNullOrWhiteSpace(mutation.Error) ? raw : mutation.Error;
                break;
            case AvatarPresetApplyResponse avatar:
                avatar.Success = false;
                avatar.Error = string.IsNullOrWhiteSpace(avatar.Error) ? raw : avatar.Error;
                break;
            case CharacterProfileMutationResponse character:
                character.Success = false;
                character.Error = string.IsNullOrWhiteSpace(character.Error) ? raw : character.Error;
                break;
            case CharacterProfileListResponse characterList:
                characterList.Success = false;
                characterList.Error = string.IsNullOrWhiteSpace(characterList.Error) ? raw : characterList.Error;
                break;
            case RoleSkillListResponse roleSkillList:
                roleSkillList.Success = false;
                roleSkillList.Error = string.IsNullOrWhiteSpace(roleSkillList.Error) ? raw : roleSkillList.Error;
                break;
            case RoleSkillMutationResponse roleSkill:
                roleSkill.Success = false;
                roleSkill.Error = string.IsNullOrWhiteSpace(roleSkill.Error) ? raw : roleSkill.Error;
                break;
            case TaskProfileMutationResponse task:
                task.Success = false;
                task.Error = string.IsNullOrWhiteSpace(task.Error) ? raw : task.Error;
                break;
            case TaskProfileListResponse taskList:
                taskList.Success = false;
                taskList.Error = string.IsNullOrWhiteSpace(taskList.Error) ? raw : taskList.Error;
                break;
            case BundleProfileMutationResponse bundle:
                bundle.Success = false;
                bundle.Error = string.IsNullOrWhiteSpace(bundle.Error) ? raw : bundle.Error;
                break;
            case BundleProfileListResponse bundleList:
                bundleList.Success = false;
                bundleList.Error = string.IsNullOrWhiteSpace(bundleList.Error) ? raw : bundleList.Error;
                break;
        }

        return parsed;
    }

    public void Dispose()
    {
        httpClient.Dispose();
    }
}
