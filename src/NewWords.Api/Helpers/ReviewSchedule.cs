namespace NewWords.Api.Helpers
{
    /// <summary>
    /// The fixed review ladder: "got it" climbs one level, "again" drops two.
    /// </summary>
    public static class ReviewSchedule
    {
        public const int MaxLevel = 5;

        /// <summary>Days until the next review after "got it", by the new level. Level 0 is unreachable that way.</summary>
        private static readonly int[] GotItDays = [0, 3, 7, 14, 30, 90];

        public static (int Level, DateOnly NextDue) Apply(int level, bool gotIt, DateOnly today)
        {
            if (!gotIt)
            {
                return (Math.Max(level - 2, 0), today.AddDays(1));
            }

            var newLevel = Math.Min(level + 1, MaxLevel);
            return (newLevel, today.AddDays(GotItDays[newLevel]));
        }

        public static DateOnly Today(TimeProvider timeProvider, TimeZoneInfo timeZone) =>
            DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), timeZone).DateTime);

        /// <summary>The stored form of a calendar date, e.g. 20261225.</summary>
        public static int ToDateNumber(DateOnly date) => date.Year * 10000 + date.Month * 100 + date.Day;
    }
}
