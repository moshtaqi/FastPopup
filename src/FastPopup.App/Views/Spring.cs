namespace FastPopup.App.Views;

/// <summary>
/// A value that moves like a spring. Changing the target part way keeps the current speed, so an
/// interrupted movement bends towards its new goal instead of restarting.
/// </summary>
public sealed class Spring
{
    private double _velocity;

    public double Value { get; private set; }
    public double Target { get; set; }

    /// <summary>Roughly how long, in seconds, the movement takes.</summary>
    public double Response { get; set; } = 0.4;

    /// <summary>1 stops without overshooting. Lower values bounce.</summary>
    public double Damping { get; set; } = 1;

    /// <summary>The smallest difference anyone could see, in the same units as the value.</summary>
    public double Precision { get; init; } = 0.002;

    public bool Settled => Math.Abs(Target - Value) < Precision && Math.Abs(_velocity) < Precision * 30;

    public void Snap(double value)
    {
        Value = Target = value;
        _velocity = 0;
    }

    public void Step(double seconds)
    {
        // Small fixed steps stay stable however long a frame took.
        var omega = 2 * Math.PI / Response;

        for (var remaining = Math.Min(seconds, 0.1); remaining > 0; remaining -= 0.002)
        {
            var dt = Math.Min(remaining, 0.002);
            _velocity += (omega * omega * (Target - Value) - 2 * Damping * omega * _velocity) * dt;
            Value += _velocity * dt;
        }

        if (Settled) Snap(Target);
    }
}
