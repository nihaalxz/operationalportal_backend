using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Sockets;
using System.Security.Claims;
using System.Threading;
using System.Threading.Tasks;
using MailKit.Net.Imap;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;
using TexasOperationalPortal.Application.Common.Interfaces.Email;
using TexasOperationalPortal.Contracts.Email;

namespace TexasOperationalPortal.Api.Controllers;

[ApiController]
[Authorize(Policy = "OperationalPortalAccess")]
[Route("api/operational/email")]
[Produces("application/json")]
public sealed class EmailController : ControllerBase
{
    private readonly IEmailService _emailService;
    private readonly IAiEmailDraftService _aiDraftService;
    private readonly ILogger<EmailController> _logger;

    public EmailController(
        IEmailService emailService,
        IAiEmailDraftService aiDraftService,
        ILogger<EmailController> logger)
    {
        _emailService = emailService;
        _aiDraftService = aiDraftService;
        _logger = logger;
    }

    private IActionResult MapEmailException(Exception ex, string title, long userId)
    {
        _logger.LogError(ex, "Email operation '{Title}' failed for UserId={UserId}", title, userId);
        return ex switch
        {
            ArgumentException or FormatException or MimeKit.ParseException =>
                Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: title),
            AuthenticationException =>
                Problem(detail: $"Email server authentication failed: {ex.Message}", statusCode: StatusCodes.Status400BadRequest, title: title),
            SmtpCommandException or SmtpProtocolException =>
                Problem(detail: $"SMTP error: {ex.Message}", statusCode: StatusCodes.Status502BadGateway, title: title),
            ImapCommandException or ImapProtocolException =>
                Problem(detail: $"IMAP error: {ex.Message}", statusCode: StatusCodes.Status502BadGateway, title: title),
            SocketException or TimeoutException or HttpRequestException =>
                Problem(detail: $"Unable to reach mail server: {ex.Message}", statusCode: StatusCodes.Status502BadGateway, title: title),
            InvalidOperationException =>
                Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: title),
            _ =>
                Problem(detail: $"Email operation failed: {ex.Message}", statusCode: StatusCodes.Status500InternalServerError, title: title)
        };
    }

    private bool TryGetUserId(out long userId)
    {
        userId = 0;
        var claim = User.FindFirst(ClaimTypes.NameIdentifier)?.Value
            ?? User.FindFirst("sub")?.Value
            ?? User.FindFirst("id")?.Value;
        return long.TryParse(claim, out userId) && userId > 0;
    }

    [HttpGet("account")]
    public async Task<IActionResult> GetAccountStatus([FromQuery] long? accountId = null, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        var res = await _emailService.GetAccountStatusAsync(userId, accountId, ct);
        return Ok(res);
    }

    [HttpPost("account/{accountId:long}/default")]
    public async Task<IActionResult> SetDefaultAccount([FromRoute] long accountId, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.SetDefaultAccountAsync(userId, accountId, ct);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status404NotFound, title: "Account Not Found");
        }
    }

    [HttpGet("oauth/google/start")]
    public async Task<IActionResult> StartGoogleOAuth([FromQuery] string? frontendOrigin, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.StartGoogleOAuthAsync(userId, frontendOrigin, ct);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Google OAuth Unavailable");
        }
    }

    [AllowAnonymous]
    [HttpGet("oauth/google/callback")]
    public async Task<IActionResult> GoogleOAuthCallback([FromQuery] string? code, [FromQuery] string? state, [FromQuery] string? error, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(error))
            return BadRequest(new { Message = $"Google authorization failed: {error}" });
        if (string.IsNullOrWhiteSpace(code) || string.IsNullOrWhiteSpace(state))
            return BadRequest(new { Message = "Missing OAuth code or state." });

        try
        {
            var redirectUrl = await _emailService.HandleGoogleOAuthCallbackAsync(code, state, ct);
            return Redirect(redirectUrl);
        }
        catch (Exception ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Google OAuth Callback Failed");
        }
    }

    [HttpPost("account/imap")]
    public async Task<IActionResult> ConnectImapAccount([FromBody] ConnectImapAccountRequest request, CancellationToken ct)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.ConnectImapAccountAsync(userId, request, ct);
            return Ok(res);
        }
        catch (Exception ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "Email Connection Failed");
        }
    }

    [HttpGet("ai/status")]
    public async Task<IActionResult> GetAiStatus(CancellationToken ct = default)
    {
        if (!TryGetUserId(out _)) return Unauthorized();
        var res = await _aiDraftService.GetStatusAsync(ct);
        return Ok(res);
    }

    [HttpPost("ai/draft")]
    public async Task<IActionResult> GenerateAiDraft([FromBody] AiDraftEmailRequest request, CancellationToken ct = default)
    {
        if (!TryGetUserId(out _)) return Unauthorized();
        try
        {
            var senderName = User?.Identity?.Name;
            var res = await _aiDraftService.GenerateDraftAsync(request, senderName, ct);
            return Ok(res);
        }
        catch (InvalidOperationException ex)
        {
            return Problem(detail: ex.Message, statusCode: StatusCodes.Status400BadRequest, title: "AI Draft Failed");
        }
    }

    [HttpDelete("account")]
    public async Task<IActionResult> DisconnectAccount([FromQuery] long? accountId = null, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        await _emailService.DisconnectAccountAsync(userId, accountId, ct);
        return NoContent();
    }

    [HttpGet("folders")]
    public async Task<IActionResult> GetFolders([FromQuery] long? accountId = null, CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.GetFoldersAsync(userId, accountId, ct);
            return Ok(res);
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Load Folders Failed", userId);
        }
    }

    [HttpGet("messages")]
    public async Task<IActionResult> ListMessages(
        [FromQuery] string folder = "inbox",
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 25,
        [FromQuery] string? q = null,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 50);
        try
        {
            var res = await _emailService.ListMessagesAsync(userId, folder, page, pageSize, q, accountId, ct);
            return Ok(res);
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "List Messages Failed", userId);
        }
    }

    [HttpGet("messages/{folder}/{messageId}")]
    public async Task<IActionResult> GetMessage(
        [FromRoute] string folder,
        [FromRoute] string messageId,
        [FromQuery] bool markAsRead = true,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.GetMessageAsync(userId, folder, messageId, markAsRead, accountId, ct);
            return res == null ? NotFound() : Ok(res);
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Load Message Failed", userId);
        }
    }

    [HttpGet("messages/{folder}/{messageId}/attachments/{attachmentId}")]
    public async Task<IActionResult> DownloadAttachment(
        [FromRoute] string folder,
        [FromRoute] string messageId,
        [FromRoute] string attachmentId,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var res = await _emailService.GetAttachmentAsync(userId, folder, messageId, attachmentId, accountId, ct);
            if (res == null) return NotFound();
            return File(res.Value.Content, res.Value.ContentType, res.Value.FileName);
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Download Attachment Failed", userId);
        }
    }

    [HttpPost("messages/send")]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> SendMessage(
        [FromForm] string to,
        [FromForm] string? cc,
        [FromForm] string? bcc,
        [FromForm] string subject,
        [FromForm] string? htmlBody,
        [FromForm] string? textBody,
        [FromForm] string? inReplyTo,
        [FromForm] string? threadId,
        [FromForm] string? draftIdToDelete,
        [FromForm] List<IFormFile>? attachments,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var uploads = await ReadAttachmentsAsync(attachments, ct);
            await _emailService.SendMessageAsync(
                userId,
                new SendEmailCommandRequest(to, cc, bcc, subject, htmlBody, textBody, inReplyTo, threadId, draftIdToDelete, uploads),
                accountId,
                ct);
            return Ok(new { Sent = true });
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Send Email Failed", userId);
        }
    }

    [HttpPost("drafts")]
    [RequestSizeLimit(25 * 1024 * 1024)]
    public async Task<IActionResult> SaveDraft(
        [FromForm] string? draftId,
        [FromForm] string? to,
        [FromForm] string? cc,
        [FromForm] string? bcc,
        [FromForm] string? subject,
        [FromForm] string? htmlBody,
        [FromForm] string? textBody,
        [FromForm] List<IFormFile>? attachments,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            var uploads = await ReadAttachmentsAsync(attachments, ct);
            var res = await _emailService.SaveDraftAsync(
                userId,
                new SaveDraftCommandRequest(draftId, to, cc, bcc, subject, htmlBody, textBody, uploads),
                accountId,
                ct);
            return Ok(res);
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Save Draft Failed", userId);
        }
    }

    [HttpPatch("messages/{folder}/{messageId}/flags")]
    public async Task<IActionResult> UpdateFlags(
        [FromRoute] string folder,
        [FromRoute] string messageId,
        [FromBody] UpdateEmailFlagsRequest request,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            await _emailService.UpdateFlagsAsync(userId, folder, messageId, request, accountId, ct);
            return NoContent();
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Update Email Flags Failed", userId);
        }
    }

    [HttpPost("messages/{folder}/{messageId}/trash")]
    public async Task<IActionResult> MoveToTrash(
        [FromRoute] string folder,
        [FromRoute] string messageId,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            await _emailService.MoveToTrashAsync(userId, folder, messageId, accountId, ct);
            return NoContent();
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Move Email to Trash Failed", userId);
        }
    }

    [HttpDelete("messages/{folder}/{messageId}")]
    public async Task<IActionResult> DeletePermanently(
        [FromRoute] string folder,
        [FromRoute] string messageId,
        [FromQuery] long? accountId = null,
        CancellationToken ct = default)
    {
        if (!TryGetUserId(out var userId)) return Unauthorized();
        try
        {
            await _emailService.DeletePermanentlyAsync(userId, folder, messageId, accountId, ct);
            return NoContent();
        }
        catch (Exception ex)
        {
            return MapEmailException(ex, "Delete Email Failed", userId);
        }
    }

    private static async Task<IReadOnlyList<EmailAttachmentUpload>> ReadAttachmentsAsync(List<IFormFile>? files, CancellationToken ct)
    {
        if (files == null || files.Count == 0) return Array.Empty<EmailAttachmentUpload>();
        var list = new List<EmailAttachmentUpload>(files.Count);
        foreach (var f in files)
        {
            if (f.Length <= 0) continue;
            using var ms = new MemoryStream();
            await f.CopyToAsync(ms, ct);
            list.Add(new EmailAttachmentUpload(f.FileName, f.ContentType ?? "application/octet-stream", ms.ToArray()));
        }
        return list;
    }
}
