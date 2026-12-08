using RabbitMQ.Client;
using System.Text.Json;

namespace KycDemo.Signup;

// The request message: API -> worker
public record SignupMessage(Guid OperationId, string Name, int DelaySeconds);

// The reply message: worker -> API
// (which request it answers is written on the envelope as CorrelationId, not in here)
public record SignupReply(string Result);

// Everything about talking to RabbitMQ (registered as a singleton)
public class SignupQueue
{
    public const string QueueName = "signups";             // requests go here
    public const string ReplyQueueName = "signup-replies"; // answers come back here

    private readonly string _uri;
    private readonly SemaphoreSlim _lock = new(1, 1); // one publish at a time on our channel
    private IChannel? _channel;

    // .NET passes in the app's configuration (appsettings.json + user secrets)
    public SignupQueue(IConfiguration config) =>
        _uri = config["RabbitMq:Uri"] ?? throw new InvalidOperationException("RabbitMq:Uri is missing");

    // API -> worker. The envelope says: "this is op-123, send the answer to signup-replies"
    public Task PublishAsync(SignupMessage message) =>
        SendAsync(QueueName, message, new BasicProperties
        {
            Persistent = true,                              // saved to disk, survives a RabbitMQ restart
            CorrelationId = message.OperationId.ToString(), // the reference number
            ReplyTo = ReplyQueueName                        // the return address
        });

    // Worker -> API. Same reference number, so the API knows which request this answers
    public Task PublishReplyAsync(string replyTo, string correlationId, SignupReply reply) =>
        SendAsync(replyTo, reply, new BasicProperties
        {
            Persistent = true,
            CorrelationId = correlationId
        });

    // The actual sending, shared by both methods above
    private async Task SendAsync<T>(string queueName, T message, BasicProperties props)
    {
        await _lock.WaitAsync();
        try
        {
            _channel ??= await OpenChannelAsync(); // connect on first use

            var body = JsonSerializer.SerializeToUtf8Bytes(message);
            await _channel.BasicPublishAsync(exchange: "", routingKey: queueName,
                                             mandatory: true, basicProperties: props, body: body);
        }
        finally
        {
            _lock.Release();
        }
    }

    // Used by the publisher, the worker and (in step 3) the reply consumer:
    // connect + make sure both queues exist
    public async Task<IChannel> OpenChannelAsync()
    {
        var factory = new ConnectionFactory
        {
            Uri = new Uri(_uri),
            ConsumerDispatchConcurrency = SignupWorker.MaxConcurrent // let consumers run many handlers in parallel
        };
        var connection = await factory.CreateConnectionAsync();
        var channel = await connection.CreateChannelAsync();

        await channel.QueueDeclareAsync(QueueName, durable: true, exclusive: false, autoDelete: false);
        await channel.QueueDeclareAsync(ReplyQueueName, durable: true, exclusive: false, autoDelete: false);
        return channel;
    }
}