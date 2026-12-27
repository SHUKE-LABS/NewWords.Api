using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using NewWords.Api.Models.DTOs.Account;
using NewWords.Api.Models.DTOs.User;
using NewWords.Api.Services;
using NewWords.Api.Services.interfaces;
using Api.Framework.Helper;
using Api.Framework.Models;
using Api.Framework.Result;
using NewWords.Api.Exceptions;

namespace NewWords.Api.Controllers
{
    [Authorize]
    public class AccountController(
        IAccountService accountService,
        IAccountDeletionService accountDeletionService,
        IEmailVerificationService emailVerificationService,
        IPasswordResetService passwordResetService,
        IOptions<JwtConfig> jwtConfig,
        ILogger<AccountController> logger) : BaseController
    {
        private const string VerificationSuccessPage =
            "<!doctype html><html lang='en'><head><meta charset='utf-8'><title>Email verified</title></head>" +
            "<body><h1>Email verified</h1><p>Your NewWords email has been verified.</p>" +
            "<p><a href='https://newwords.shukebeta.com'>Open NewWords</a></p></body></html>";

        /// <summary>
        /// Returns a new JWT with the normal lifetime for the session of the presented one. The
        /// presented JWT stays valid, so requests already on their way with it still work.
        /// </summary>
        [HttpPost]
        public ApiResult<JwtToken> RefreshToken()
        {
            var config = jwtConfig.Value;
            return new SuccessfulResult<JwtToken>(new JwtToken
            {
                Token = TokenHelper.JwtTokenGenerator(
                    SessionClaims.Renew(User),
                    config.Issuer,
                    config.SymmetricSecurityKey,
                    config.TokenExpiresInDays),
            });
        }

        /// <summary>
        /// Ends all sessions of the authenticated user, including the one that makes this call.
        /// </summary>
        [HttpPost]
        public async Task<ApiResult> SignOutEverywhere()
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!long.TryParse(userIdString, out var userId))
            {
                throw new BusinessException("Invalid user ID.");
            }

            var success = await accountService.SignOutEverywhereAsync(userId);
            return success
                ? Success("Signed out on all devices.")
                : Fail("Account not found.");
        }

        /// <summary>
        /// Updates the current user's language preferences.
        /// </summary>
        /// <param name="updateDto">The language preferences to update.</param>
        /// <returns>Confirmation of update.</returns>
        [HttpPut]
        public async Task<ApiResult> UpdateLanguages([FromBody] UpdateLanguagesRequestDto updateDto)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!long.TryParse(userIdString, out var userId))
            {
                throw new BusinessException("Invalid user ID.");
            }

            var success = await accountService.UpdateUserLanguagesAsync(userId, updateDto);
            if (!success)
            {
                return Fail("User not found or language update failed.");
            }

            return Success("Languages updated successfully.");
        }

        /// <summary>
        /// Sends a single-use verification link to the authenticated user's email address.
        /// </summary>
        [HttpPost]
        public async Task<ApiResult> SendVerificationEmail(CancellationToken cancellationToken)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdString, out var userId))
            {
                throw new BusinessException("Invalid user ID.");
            }

            await emailVerificationService.SendVerificationEmailAsync(userId, cancellationToken);
            return Success("Verification email sent.");
        }

        /// <summary>
        /// Consumes a verification link. The result is an HTML page because this action is opened
        /// directly by a browser from the email message.
        /// </summary>
        [AllowAnonymous]
        [HttpGet]
        [Produces("text/html")]
        public async Task<IActionResult> VerifyEmail(
            [FromQuery] string? token,
            CancellationToken cancellationToken)
        {
            try
            {
                await emailVerificationService.VerifyEmailAsync(token ?? string.Empty, cancellationToken);
                return Content(VerificationSuccessPage, "text/html; charset=utf-8");
            }
            catch (BusinessException exception)
            {
                return VerificationFailurePage(
                    exception.Message,
                    exception.ErrorCode,
                    StatusCodes.Status400BadRequest);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Unexpected email verification failure");
                return VerificationFailurePage(
                    "An unexpected error occurred while verifying your email. Please try again later.",
                    500,
                    StatusCodes.Status500InternalServerError);
            }
        }

        /// <summary>
        /// Sends a password-reset mail. The answer is the same whether or not a mail was sent, so it
        /// does not reveal which addresses have an account.
        /// </summary>
        [AllowAnonymous]
        [HttpPost]
        public async Task<ApiResult> RequestPasswordReset(
            RequestPasswordResetRequest request,
            CancellationToken cancellationToken)
        {
            await passwordResetService.RequestAsync(request.Email, cancellationToken);
            return Success("If this email address has an account, we have sent a message to it.");
        }

        /// <summary>
        /// Shows the new-password form for a link from a password-reset mail. It changes nothing, so a
        /// mail scanner that opens the link does not use it up.
        /// </summary>
        [AllowAnonymous]
        [HttpGet]
        [Produces("text/html")]
        public Task<IActionResult> ResetPassword([FromQuery] string? token)
        {
            return PasswordResetPageAsync(async () =>
            {
                await passwordResetService.EnsureValidTokenAsync(token ?? string.Empty);
                return PasswordResetPages.Form(token!);
            });
        }

        /// <summary>
        /// Sets the new password. The fields have no validation attributes because a browser needs an
        /// HTML page, not the automatic JSON error.
        /// </summary>
        [AllowAnonymous]
        [HttpPost]
        [Produces("text/html")]
        public Task<IActionResult> ResetPassword(
            [FromForm] string? token,
            [FromForm] string? password,
            [FromForm] string? confirmation)
        {
            return PasswordResetPageAsync(async () =>
            {
                var problem = PasswordResetService.FindPasswordProblem(password) ??
                              (password == confirmation ? null : "The two passwords are not the same.");
                if (problem != null)
                {
                    // With a dead link the form is useless, whatever the password is.
                    await passwordResetService.EnsureValidTokenAsync(token ?? string.Empty);
                    return PasswordResetPages.Form(token!, problem);
                }

                await passwordResetService.ResetAsync(token ?? string.Empty, password!);
                return PasswordResetPages.Success();
            });
        }

        /// <summary>
        /// Sets the first password of an account that has none, confirmed by a new ID token of its linked
        /// Google or Apple account. Returns error 40301 when the token does not confirm the account and
        /// 40902 when the account already has a password.
        /// </summary>
        [HttpPost]
        public async Task<ApiResult> SetPassword(SetPasswordRequest request)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdString, out var userId))
            {
                throw new BusinessException("Invalid user ID.");
            }

            await accountService.SetFirstPasswordAsync(userId, request);
            return Success("Password set successfully.");
        }

        /// <summary>
        /// Permanently deletes the authenticated user's account and personal data.
        /// Password accounts must provide their password in the optional JSON body; passwordless
        /// Google or Apple accounts may send an empty body. Legacy ID-token fields are ignored.
        /// </summary>
        /// <param name="request">Optional password confirmation.</param>
        [HttpDelete("/account/delete")]
        public async Task<ApiResult> DeleteAccount(
            [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] DeleteAccountRequest? request = null)
        {
            var userIdString = User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (!int.TryParse(userIdString, out var userId))
            {
                throw new BusinessException("Invalid user ID.");
            }

            var success = await accountDeletionService.DeleteAccountAsync(userId, request);
            return success
                ? Success("Account and personal data deleted successfully.")
                : Fail("Account not found or deletion failed.");
        }

        private async Task<IActionResult> PasswordResetPageAsync(Func<Task<ContentResult>> createPage)
        {
            // The link holds the token: keep it out of caches and out of the Referer header.
            Response.Headers.CacheControl = "no-store";
            Response.Headers["Referrer-Policy"] = "no-referrer";
            try
            {
                return await createPage();
            }
            catch (BusinessException exception)
            {
                return PasswordResetPages.Failure(exception.Message, StatusCodes.Status400BadRequest);
            }
            catch (Exception exception)
            {
                logger.LogError(exception, "Unexpected password reset failure");
                return PasswordResetPages.Failure(
                    "An unexpected error occurred. Please try again later.",
                    StatusCodes.Status500InternalServerError);
            }
        }

        private static ContentResult VerificationFailurePage(string message, int errorCode, int statusCode)
        {
            var encodedMessage = HtmlEncoder.Default.Encode(message);
            var page = string.Concat(
                "<!doctype html><html lang='en'><head><meta charset='utf-8'>",
                "<title>Email verification failed</title></head><body>",
                "<h1>Email verification failed</h1><p>",
                encodedMessage,
                "</p><p>Error code: ",
                errorCode,
                "</p><p><a href='https://newwords.shukebeta.com'>Open NewWords</a>",
                "</p></body></html>");
            return new ContentResult
            {
                Content = page,
                ContentType = "text/html; charset=utf-8",
                StatusCode = statusCode,
            };
        }
    }
}
