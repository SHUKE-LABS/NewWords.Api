using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Mvc;
using NewWords.Api.Constants;

namespace NewWords.Api.Controllers;

/// <summary>The HTML pages behind a password-reset link.</summary>
internal static class PasswordResetPages
{
    public static ContentResult Form(string token, string? problem = null)
    {
        var message = problem == null ? string.Empty : $"<p role='alert'>{Encode(problem)}</p>";
        // The relative action drops the query string, so the token is not in the URL of the POST.
        return Page(
            "Set a new password",
            $"""
             {message}
             <form method='post' action='ResetPassword'>
             <input type='hidden' name='token' value="{Encode(token)}">
             <p><label>New password (at least {AuthConstants.MinPasswordLength} characters)<br>
             <input type='password' name='password' autocomplete='new-password' minlength='{AuthConstants.MinPasswordLength}' required></label></p>
             <p><label>New password again<br>
             <input type='password' name='confirmation' autocomplete='new-password' required></label></p>
             <button type='submit'>Save password</button>
             </form>
             """,
            problem == null ? StatusCodes.Status200OK : StatusCodes.Status400BadRequest);
    }

    public static ContentResult Success()
    {
        return Page(
            "Password changed",
            "<p>All devices were signed out. You can now sign in with your new password.</p>" + HomeLink,
            StatusCodes.Status200OK);
    }

    public static ContentResult Failure(string message, int statusCode)
    {
        return Page("Password not changed", $"<p>{Encode(message)}</p>{HomeLink}", statusCode);
    }

    private const string HomeLink = "<p><a href='https://newwords.shukebeta.com'>Open NewWords</a></p>";

    private static ContentResult Page(string title, string body, int statusCode)
    {
        return new ContentResult
        {
            Content = "<!doctype html><html lang='en'><head><meta charset='utf-8'>" +
                      "<meta name='viewport' content='width=device-width, initial-scale=1'>" +
                      $"<title>{title}</title></head><body><h1>{title}</h1>{body}</body></html>",
            ContentType = "text/html; charset=utf-8",
            StatusCode = statusCode,
        };
    }

    private static string Encode(string value)
    {
        return HtmlEncoder.Default.Encode(value);
    }
}
