namespace EngineNS;

public struct Vector2
{
    public float X, Y;
}

public static class Exports
{
    [NativeCallable("Twice")]
    public static int Multiply(int n) => 2 * n;

    [NativeCallable]
    public static unsafe Vector2 Offset(Pair* delta, Vector2 value, bool swap)
    {
        if (swap) (value.X, value.Y) = (value.Y, value.X);
        value.X += delta->X;
        value.Y += delta->Y;
        return value;
    }
}
