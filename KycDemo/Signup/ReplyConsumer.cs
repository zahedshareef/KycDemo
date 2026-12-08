using Microsoft.AspNetCore.SignalR;
using RabbitMQ.Client;
using RabbitMQ.Client.Events;
using System.Text.Json;

namespace KycDemo.Signup;

// Runs in the background for the app's whole life, reading answers from "signup-replies"
public class ReplyConsumer(SignupQueue queue, OperationStore operations, ReplyWaiter replies,
                           IHubContext<SignupHub> hub) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var channel = await queue.OpenChannelAsync();

        var consumer = new AsyncEventingBasicConsumer(channel);
        consumer.ReceivedAsync += async (_, ea) =>
        {
            var reply = JsonSerializer.Deserialize<SignupReply>(ea.Body.Span)!;

            // The reference number on the envelope tells us which request this answers
            if (Guid.TryParse(ea.BasicProperties.CorrelationId, out var operationId))
            {
                // 1. Always save the result (and when it arrived), so anyone checking later will see it
                await operations.MarkCompletedAsync(operationId, reply.Result);

                // 2. If the HTTP request is still inside its 3 s wait, wake it up
                replies.Complete(operationId, reply.Result);

                // 3. Push it to anyone watching this operation over SignalR (no polling needed)
                await hub.Clients.Group(operationId.ToString())
                         .SendAsync("Completed", operationId, reply.Result);
            }

            // Done with this reply - RabbitMQ can delete it
            await channel.BasicAckAsync(ea.DeliveryTag, multiple: false);
        };

        await channel.BasicConsumeAsync(SignupQueue.ReplyQueueName, autoAck: false, consumer: consumer);
    }
}