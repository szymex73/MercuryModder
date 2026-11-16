namespace MercuryModder.Helpers;

public static class DateHelper
{
    public static int ToWaccaTime(this DateTimeOffset? date)
    {
        if (date == null) return 0;

        return date.Value.Year * 1000000
            + date.Value.Month * 10000
            + date.Value.Day * 100
            + date.Value.Offset.Hours;
    }

    public static DateTimeOffset? FromWaccaTime(int offset)
    {
        if (offset == 0) return null;
        
        // YYYYMMDDHH - 2026101701
        int year = (offset / 1000000) % 10000;
        int month = (offset / 10000) % 100;
        int day = (offset / 100) % 100;
        int hour = offset % 100;

        return new DateTimeOffset(year, month, day, hour, 0, 0, TimeSpan.Zero);
    }
}
