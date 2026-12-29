using System.Text.Json.Serialization;
using AIUsageMonitor.Models;

namespace AIUsageMonitor.Services;

// Keep the existing on-disk property names and defaults under full trimming.
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(string[][]))]
[JsonSerializable(typeof(ProjectDocument))]
#if MAC_PERSONAL
[JsonSerializable(typeof(PickerAccount[]))]
#endif
[JsonSerializable(typeof(NotificationSettings))]
[JsonSerializable(typeof(WorkspaceViewOptions))]
[JsonSerializable(typeof(List<CloudAccount>))]
[JsonSerializable(typeof(List<CodexAccount>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, TokenStorageService.StoredTokenSet>))]
[JsonSerializable(typeof(AccountCleanup.Target))]
[JsonSerializable(typeof(AccountCleanup.Owner[]))]
[JsonSerializable(typeof(List<ApiProjectAccount>))]
[JsonSerializable(typeof(ApiProjectAccount[]))]
internal partial class MacStorageJson : JsonSerializerContext;
