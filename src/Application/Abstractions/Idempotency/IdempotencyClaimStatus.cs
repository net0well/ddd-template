namespace Application.Abstractions.Idempotency;

public enum IdempotencyClaimStatus
{
    /// <summary>The key is this request's: run it.</summary>
    Claimed = 0,

    /// <summary>The same request is still running (another tab, a retry sent too early).</summary>
    InProgress = 1,

    /// <summary>The same request already completed: answer with its response.</summary>
    Completed = 2,

    /// <summary>The key was used for a different request (another body or query string).</summary>
    KeyReused = 3
}
