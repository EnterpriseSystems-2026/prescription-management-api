namespace PrescriptionManagement.Application.Customers;

public sealed class CustomerWindow(TimeProvider clock, int attemptsPerMinute = 5)
{
    private readonly int limit = attemptsPerMinute switch
    {
        > 0 and <= 1000 and var value => value,
        _ => throw new InvalidOperationException("Invalid customer verification limit.")
    };
    private readonly Dictionary<string, Queue<DateTimeOffset>> attempts = new();

    public int Admit(string staff)
    {
        lock (attempts)
        {
            var now = clock.GetUtcNow();
            foreach (var item in attempts)
                if (item.Value.Last() <= now) attempts.Remove(item.Key);
            if (!attempts.TryGetValue(staff, out var window)) attempts[staff] = window = new();
            while (window.TryPeek(out var expiry) && expiry <= now) window.Dequeue();
            if (window.Count >= limit) return (int)Math.Ceiling((window.Peek() - now).TotalSeconds);
            window.Enqueue(now.AddSeconds(60));
            return 0;
        }
    }
}
