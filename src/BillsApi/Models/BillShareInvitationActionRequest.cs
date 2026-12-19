namespace BillsApi.Models;

/// <summary>
/// Request to accept or decline a bill share invitation.
/// </summary>
public record BillShareInvitationActionRequest(string Token);
