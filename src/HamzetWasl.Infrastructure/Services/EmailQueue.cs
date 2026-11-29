using System.Threading.Channels;
using HamzetWasl.Application.Interfaces;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace HamzetWasl.Infrastructure.Services;

public sealed class EmailQueue : BackgroundService, IEmailQueue
{
    private readonly Channel<(string To, string Subject, string Body)> _channel =
        Channel.CreateBounded<(string, string, string)>(new BoundedChannelOptions(500) { FullMode = BoundedChannelFullMode.DropWrite });
    private readonly IServiceScopeFactory _scopes;
    private readonly ILogger<EmailQueue> _logger;

    public EmailQueue(IServiceScopeFactory scopes, ILogger<EmailQueue> logger)
    {
        _scopes = scopes;
        _logger = logger;
    }

    public void Enqueue(string to, string subject, string htmlBody)
    {
        if (!_channel.Writer.TryWrite((to, subject, htmlBody)))
        {
            _logger.LogWarning("Email queue is full, one message was dropped.");
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (to, subject, body) in _channel.Reader.ReadAllAsync(stoppingToken))
        {
            try
            {
                using var scope = _scopes.CreateScope();
                await scope.ServiceProvider.GetRequiredService<IEmailSender>().SendAsync(to, subject, body, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "A queued email could not be sent.");
            }
        }
    }
}
