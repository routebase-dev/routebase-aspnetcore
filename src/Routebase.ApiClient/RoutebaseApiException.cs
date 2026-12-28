namespace Routebase.ApiClient;

/// <summary>
/// Exception thrown when an API request fails.
/// </summary>
public class RoutebaseApiException : Exception
{
    public int StatusCode { get; }
    public string? ResponseBody { get; }

    public RoutebaseApiException(string message, int statusCode, string? responseBody)
        : base(message)
    {
        StatusCode = statusCode;
        ResponseBody = responseBody;
    }
}
