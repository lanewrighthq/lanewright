namespace Engine.LoadTests.Populations;

/// <summary>
/// A share realised by a counter, not by chance (K115): the item at <c>index</c> is a hit when the running count
/// <c>floor(n * share)</c> rises, so any prefix of the sequence is within one item of the exact share. Decimal arithmetic,
/// so a share such as 0.1 never rounds a count down.
/// </summary>
internal static class Shares
{
    public static bool Hit(long index, double share) => Hit(index, (decimal)share, 1m);

    /// <param name="part">The numerator of the share.</param>
    /// <param name="whole">The denominator of the share.</param>
    public static bool Hit(long index, decimal part, decimal whole) =>
        Math.Floor((index + 1) * part / whole) > Math.Floor(index * part / whole);

    /// <summary>How many of the first <paramref name="count"/> items are hits.</summary>
    public static long CountOf(long count, decimal share) => (long)Math.Floor(count * share);
}
