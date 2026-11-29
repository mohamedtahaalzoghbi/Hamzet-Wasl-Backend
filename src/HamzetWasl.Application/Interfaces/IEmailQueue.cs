namespace HamzetWasl.Application.Interfaces;

/// <summary>F-15: hands an email to a background worker so the request does not wait for the mail provider.</summary>
public interface IEmailQueue
{
    void Enqueue(string to, string subject, string htmlBody);
}
