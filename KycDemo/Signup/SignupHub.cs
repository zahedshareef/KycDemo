using Microsoft.AspNetCore.SignalR;

namespace KycDemo.Signup;

// The SignalR "room" clients connect to, at /hubs/signup.
// A client calls Watch(operationId) to say: "send me the result of this operation when it's ready".
public class SignupHub : Hub
{
    public Task Watch(Guid operationId) =>
        Groups.AddToGroupAsync(Context.ConnectionId, operationId.ToString());
}