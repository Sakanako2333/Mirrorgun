namespace RonMods.Contracts;

/// <summary>Marks an exception of the framework whose message is ours: complete, in the player's language, to be shown as it is.</summary>
public static class PlayerMessage
{
    private const string Mark = "Mirrorgun.ForPlayer";

    public static T ForPlayer<T>(this T exception) where T : Exception
    {
        exception.Data[Mark] = true;
        return exception;
    }

    public static bool IsForPlayer(this Exception exception) => exception.Data.Contains(Mark);
}
