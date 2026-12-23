namespace CMSAPI.Application.Interfaces;

public interface IEmailService
{
    /// <summary>Sends the OTP verification email. Returns false (never throws) on any send
    /// failure -- AuthService already keeps the OTP usable via the DB/audit log regardless of
    /// delivery outcome (see RequestOtpCoreAsync), so a failed send shouldn't fail the request.</summary>
    Task<bool> SendOtpEmailAsync(string recipientEmail, string otp, int expiryMinutes);

    /// <summary>Sends one plain email with an HTML body (careers: the applicant's receipt and the team's alert).
    /// Returns false, never throws, when SMTP is not set up or the send fails.</summary>
    Task<bool> SendAsync(string recipientEmail, string subject, string htmlBody, string? replyTo = null);
}
