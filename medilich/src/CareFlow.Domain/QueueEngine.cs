namespace CareFlow.Domain;

public static class QueueEngine
{
    public static int ComputeNextQueueNumber(IEnumerable<int> existingQueueNumbers)
    {
        int max = 0;
        foreach (int q in existingQueueNumbers)
        {
            if (q > max) max = q;
        }
        return max + 1;
    }

    public static int EstimateWaitMinutes(int zeroBasedPosition, int averageSlotMinutes)
    {
        if (zeroBasedPosition <= 0) return 0;
        int clampedSlot = Math.Clamp(averageSlotMinutes, 10, 60);
        return zeroBasedPosition * clampedSlot;
    }

    public static string MaskPatientName(string? fullName)
    {
        var parts = (fullName ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return "***";
        if (parts.Length == 1) return parts[0][0] + "***";
        return $"{parts[0]} *** {parts[^1]}";
    }
}
