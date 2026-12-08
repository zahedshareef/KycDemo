using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

namespace KycDemo.Signup;

// Runs in the background for the app's whole life, processing queued signups
public class SignupWorker(SignupQueue queue, OperationStore operations) : BackgroundService
{
    public const ushort MaxConcurrent = 100; // max provider calls at the same time

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = await queue.OpenChannelAsync();

        // Give this worker at most 100 unfinished messages at a time
        await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: MaxConcurrent, global: false);

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            var message = JsonSerializer.Deserialize<SignupMessage>(ea.Body.Span)!;
            await operations.MarkProcessingAsync(message.OperationId); // status: Sent -> Processing

            Interlocked.Decrement(ref Stats.Queued);
            Interlocked.Increment(ref Stats.Processing);

            await FakeProvider.VerifyAsync(message.DelaySeconds); // slow call, no thread held

            Interlocked.Decrement(ref Stats.Processing);
            Interlocked.Increment(ref Stats.Completed);

            // Send the answer to the return address on the envelope, with the same reference number
            var replyTo = ea.BasicProperties.ReplyTo ?? SignupQueue.ReplyQueueName;
            var correlationId = ea.BasicProperties.CorrelationId ?? message.OperationId.ToString();
            await queue.PublishReplyAsync(replyTo, correlationId, new SignupReply($"{message.Name} verified"));

            // Only now tell RabbitMQ "done, you can delete it".
            // If the app crashes before this line, the request is delivered again - never lost.
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
        };

        await channel.BasicConsumeAsync(SignupQueue.QueueName, autoAck: false, consumer: consumer);
    }
}