namespace LyrionVoiceMcp.Contracts;

public sealed record OnlineProviderResponse(string Id, string DisplayName, string Status);

public sealed record OnlineProviderInventoryResponse(OnlineProviderResponse[] Providers, bool Refreshing);
