using System.ComponentModel;

namespace LyrionVoiceMcp.Contracts;

public sealed class McpPromptAttribute(string text) : DescriptionAttribute(McpPrompts.ForAgent(text));
