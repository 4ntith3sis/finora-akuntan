namespace Finora.Domain.Entities;

/// <summary>
/// Per-year journal-number counter. The row is advanced atomically with an
/// INSERT ... ON CONFLICT DO UPDATE ... RETURNING statement so concurrent
/// journal creations always receive distinct numbers (row lock).
/// </summary>
public sealed class JournalSequence
{
    public int Year { get; set; }
    public int LastNumber { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}
