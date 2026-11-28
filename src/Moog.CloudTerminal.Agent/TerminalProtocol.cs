namespace Moog.CloudTerminal.Agent;

public sealed record ClientMessage(string Type, string? Shell = null, string? Data = null, int? Columns = null, int? Rows = null);
public sealed record ServerMessage(string Type, string? Message = null, string? Data = null, uint? ProcessId = null);
