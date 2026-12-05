namespace Restaurant.Common.Exceptions;

public sealed class ManagementException(int statusCode, string message, string? code = null) : Exception(message)
{
    public string? Code { get; } = code;

    public int StatusCode { get; } = statusCode;
}
