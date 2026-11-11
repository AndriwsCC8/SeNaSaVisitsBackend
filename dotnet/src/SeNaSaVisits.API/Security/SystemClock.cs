using SeNaSaVisits.Application.Interfaces;

namespace SeNaSaVisits.API.Security;

public sealed class SystemClock : IClock
{
    public DateTime UtcNow => DateTime.UtcNow;
}
