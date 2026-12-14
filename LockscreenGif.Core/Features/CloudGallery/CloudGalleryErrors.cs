using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Authentication;

namespace LockscreenGif.Core.Features.CloudGallery;

public enum CloudGalleryErrorKind
{
    Offline,
    Timeout,
    RateLimited,
    NotFound,
    ServerError,
    Forbidden,
    Tls,
    Damaged,
    DiskFull,
    Cancelled,
    Unknown,
}

public sealed class CloudGalleryException : Exception
{
    public CloudGalleryErrorKind ErrorKind { get; }
    public HttpStatusCode? StatusCode { get; }

    public CloudGalleryException(
        CloudGalleryErrorKind errorKind,
        string message,
        Exception? innerException = null,
        HttpStatusCode? statusCode = null
    )
        : base(message, innerException)
    {
        ErrorKind = errorKind;
        StatusCode = statusCode;
    }
}

public static class CloudErrorMessages
{
    public static string GetFriendlyMessage(CloudGalleryErrorKind kind) =>
        kind switch
        {
            CloudGalleryErrorKind.Offline => "You appear to be offline. Check your internet connection and try again.",
            CloudGalleryErrorKind.Timeout => "The connection timed out. Please try again.",
            CloudGalleryErrorKind.RateLimited => "Too many requests right now. Please wait a moment and try again.",
            CloudGalleryErrorKind.NotFound => "This lockscreen isn't available yet. Check back soon.",
            CloudGalleryErrorKind.ServerError => "The cloud server had a temporary problem. Please try again later.",
            CloudGalleryErrorKind.Forbidden => "Access to this lockscreen was denied by the server.",
            CloudGalleryErrorKind.Tls => "Could not establish a secure HTTPS connection.",
            CloudGalleryErrorKind.Damaged => "This download is damaged. Try again.",
            CloudGalleryErrorKind.DiskFull => "Not enough free disk space to save this download.",
            CloudGalleryErrorKind.Cancelled => "Download cancelled.",
            _ => "Something went wrong while accessing the cloud gallery. Please try again.",
        };

    public static CloudGalleryErrorKind ClassifyStatusCode(HttpStatusCode statusCode) =>
        statusCode switch
        {
            HttpStatusCode.NotFound or HttpStatusCode.Gone => CloudGalleryErrorKind.NotFound,
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => CloudGalleryErrorKind.Forbidden,
            HttpStatusCode.TooManyRequests => CloudGalleryErrorKind.RateLimited,
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => CloudGalleryErrorKind.Timeout,
            _ when (int)statusCode >= 500 => CloudGalleryErrorKind.ServerError,
            _ => CloudGalleryErrorKind.Unknown,
        };

    public static CloudGalleryErrorKind ClassifyException(Exception ex)
    {
        if (ex is CloudGalleryException cge)
        {
            return cge.ErrorKind;
        }

        if (ex is OperationCanceledException)
        {
            return ex.InnerException is TimeoutException ? CloudGalleryErrorKind.Timeout : CloudGalleryErrorKind.Cancelled;
        }

        if (ex is TimeoutException)
        {
            return CloudGalleryErrorKind.Timeout;
        }

        if (ex is AuthenticationException)
        {
            return CloudGalleryErrorKind.Tls;
        }

        if (ex is HttpRequestException hre)
        {
            if (hre.StatusCode.HasValue)
            {
                return ClassifyStatusCode(hre.StatusCode.Value);
            }

            if (hre.HttpRequestError == HttpRequestError.SecureConnectionError)
            {
                return CloudGalleryErrorKind.Tls;
            }

            if (hre.InnerException is AuthenticationException)
            {
                return CloudGalleryErrorKind.Tls;
            }

            if (hre.InnerException is SocketException se && se.SocketErrorCode == SocketError.TimedOut)
            {
                return CloudGalleryErrorKind.Timeout;
            }

            return CloudGalleryErrorKind.Offline;
        }

        if (ex is SocketException socketEx)
        {
            return socketEx.SocketErrorCode == SocketError.TimedOut ? CloudGalleryErrorKind.Timeout : CloudGalleryErrorKind.Offline;
        }

        if (ex is IOException ioEx)
        {
            // ERROR_DISK_FULL (0x80070070) or ERROR_HANDLE_DISK_FULL (0x80070027)
            var hr = ioEx.HResult;
            if (hr == unchecked((int)0x80070070) || hr == unchecked((int)0x80070027))
            {
                return CloudGalleryErrorKind.DiskFull;
            }
        }

        if (ex is InvalidDataException)
        {
            return CloudGalleryErrorKind.Damaged;
        }

        return CloudGalleryErrorKind.Unknown;
    }
}
