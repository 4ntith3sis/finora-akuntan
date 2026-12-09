namespace Finora.API.Contracts;

public sealed record ApiResponse<T>(bool Success, string Message, T? Data, object? Errors = null);
