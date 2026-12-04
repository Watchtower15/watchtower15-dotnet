namespace WatchTower15;

/// <summary>A 401, or an ingest 403: the credential was refused. (Not PHP's <c>AuthenticationException</c>, which would meet <c>System.Security.Authentication.AuthenticationException</c>.)</summary>
public class ApiAuthenticationException : ApiException
{
    /// <summary>An exception with no message.</summary>
    public ApiAuthenticationException()
    {
    }

    /// <summary>An exception with a message.</summary>
    /// <param name="message">What the answer said.</param>
    public ApiAuthenticationException(string message)
        : base(message)
    {
    }

    /// <summary>An exception with a message and its cause.</summary>
    /// <param name="message">What the answer said.</param>
    /// <param name="innerException">The cause.</param>
    public ApiAuthenticationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
