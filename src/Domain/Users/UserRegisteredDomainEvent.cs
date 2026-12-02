using SharedKernel.Events;

namespace Domain.Users;

/// <remarks>
/// Only the id: events are stored in the outbox, so personal data such as the e-mail stays out of them (LGPD/GDPR)
/// and handlers load what they need. Messages written when the event also carried the e-mail are still read; the
/// extra property is ignored.
/// </remarks>
[DomainEventName("users.registered")]
public sealed record UserRegisteredDomainEvent(Guid UserId) : IDomainEvent;
