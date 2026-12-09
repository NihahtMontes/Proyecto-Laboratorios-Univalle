namespace Laboratorios.Tests;

/// <summary>Reloj fijo para las pruebas: «ahora» es la fecha y hora de Bolivia indicada.</summary>
public sealed class FixedTimeProvider : TimeProvider
{
    private readonly DateTimeOffset _utcNow;

    /// <param name="boliviaNow">Fecha y hora local de Bolivia (UTC-4).</param>
    public FixedTimeProvider(DateTime boliviaNow) =>
        _utcNow = new DateTimeOffset(DateTime.SpecifyKind(boliviaNow, DateTimeKind.Unspecified), TimeSpan.FromHours(-4));

    public override DateTimeOffset GetUtcNow() => _utcNow.ToUniversalTime();
}
