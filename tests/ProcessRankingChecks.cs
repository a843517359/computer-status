using System;
using System.Collections.Generic;

namespace QingMonitor
{
    public static class ProcessRankingChecks
    {
        public static void Run()
        {
            CheckDifferentRankingsAndStableInput();
            CheckTiesAndUnavailableSecondaryMetrics();
            CheckInvalidPrimaryMetricsAndIdentity();
            CheckCountAndEmptyInputs();
        }

        private static void CheckDifferentRankingsAndStableInput()
        {
            ProcessSample cpuHeavy = Sample(3, 85, 100);
            ProcessSample memoryHeavy = Sample(7, 2, 900);
            ProcessSample quiet = Sample(9, 0, 0);
            Snapshot snapshot = new Snapshot { Processes = new List<ProcessSample> { quiet, memoryHeavy, cpuHeavy } };
            List<ProcessSample> original = new List<ProcessSample>(snapshot.Processes);
            ExpectIds(ProcessRanking.Select(snapshot, "cpu", 5), 3, 7, 9);
            ExpectIds(ProcessRanking.Select(snapshot, "memory", 5), 7, 3, 9);
            ExpectIds(ProcessRanking.Select(snapshot, null, 1), 3);
            ExpectIds(ProcessRanking.Select(snapshot, "MEMORY", 1), 7);
            for (int i = 0; i < original.Count; i++)
                Check(object.ReferenceEquals(snapshot.Processes[i], original[i]), "The source list was reordered or replaced.");
            Check(object.ReferenceEquals(ProcessRanking.Select(snapshot, "cpu", 1)[0], cpuHeavy), "Rankings must reuse the sampled record.");
            Check(cpuHeavy.CpuPercent == 85 && cpuHeavy.MemoryBytes == 100 && memoryHeavy.CpuPercent == 2 && memoryHeavy.MemoryBytes == 900,
                "Ranking changed a sampled metric.");
        }

        private static void CheckTiesAndUnavailableSecondaryMetrics()
        {
            ProcessSample missingMemory = Sample(1, 10, long.MaxValue);
            missingMemory.MemoryAvailable = false;
            ProcessSample negativeMemory = Sample(2, 10, -1);
            Snapshot cpuTies = SnapshotOf(missingMemory, Sample(8, 10, 50), Sample(4, 10, 50), Sample(6, 10, 0), negativeMemory);
            ExpectIds(ProcessRanking.Select(cpuTies, "cpu", 5), 4, 8, 6, 1, 2);

            ProcessSample missingCpu = Sample(1, 99, 50);
            missingCpu.CpuAvailable = false;
            ProcessSample invalidCpu = Sample(2, double.NaN, 50);
            Snapshot memoryTies = SnapshotOf(missingCpu, Sample(8, 10, 50), Sample(4, 10, 50), Sample(6, 0, 50), invalidCpu);
            ExpectIds(ProcessRanking.Select(memoryTies, "memory", 5), 4, 8, 6, 1, 2);
        }

        private static void CheckInvalidPrimaryMetricsAndIdentity()
        {
            ProcessSample missingCpu = Sample(11, 90, 10); missingCpu.CpuAvailable = false;
            ProcessSample missingMemory = Sample(12, 4, 10000); missingMemory.MemoryAvailable = false;
            ProcessSample unnamed = Sample(13, 90, 9999); unnamed.Name = null;
            ProcessSample emptyName = Sample(14, 90, 9999); emptyName.Name = "";
            ProcessSample blankName = Sample(15, 90, 9999); blankName.Name = "   ";
            Snapshot snapshot = SnapshotOf(null, Sample(0, 100, 9999), Sample(-3, 90, 9999), unnamed, emptyName, blankName,
                Sample(1, double.NaN, 1), Sample(2, double.PositiveInfinity, 2), Sample(3, double.NegativeInfinity, 3),
                Sample(4, -0.1, 4), Sample(5, 100.1, 5), missingCpu, missingMemory, Sample(16, 0, -1), Sample(17, 100, 0));
            ExpectIds(ProcessRanking.Select(snapshot, "cpu", 5), 17, 12, 16);
            ExpectIds(ProcessRanking.Select(snapshot, "memory", 5), 11, 5, 4, 3, 2);
            // Invalid secondary CPU readings all tie below a real zero-percent reading.
            ExpectIds(ProcessRanking.Select(SnapshotOf(Sample(1, double.PositiveInfinity, 5), Sample(2, -1, 5), Sample(3, 101, 5),
                Sample(4, 0, 5), Sample(5, double.NegativeInfinity, 5)), "memory", 5), 4, 1, 2, 3, 5);
        }

        private static void CheckCountAndEmptyInputs()
        {
            Check(ProcessRanking.Select(null, "cpu", 5).Count == 0, "Null snapshots must produce an empty result.");
            Check(ProcessRanking.Select(new Snapshot { Processes = null }, "memory", 5).Count == 0, "Null process lists must produce an empty result.");
            Check(ProcessRanking.Select(new Snapshot(), "cpu", 5).Count == 0, "Empty process lists must produce an empty result.");
            Snapshot snapshot = SnapshotOf(Sample(1, 1, 1), Sample(2, 2, 2), Sample(3, 3, 3), Sample(4, 4, 4), Sample(5, 5, 5), Sample(6, 6, 6));
            ExpectIds(ProcessRanking.Select(snapshot, "cpu", int.MinValue), 6);
            ExpectIds(ProcessRanking.Select(snapshot, "cpu", 0), 6);
            ExpectIds(ProcessRanking.Select(snapshot, "cpu", 3), 6, 5, 4);
            ExpectIds(ProcessRanking.Select(snapshot, "memory", int.MaxValue), 6, 5, 4, 3, 2);
            Check(snapshot.Processes.Count == 6, "Trimming a ranking removed input records.");
        }

        private static Snapshot SnapshotOf(params ProcessSample[] samples)
        {
            return new Snapshot { Processes = new List<ProcessSample>(samples) };
        }

        private static ProcessSample Sample(int id, double cpu, long memory)
        {
            return new ProcessSample { Id = id, Name = "Process " + id, CpuPercent = cpu, CpuAvailable = true, MemoryBytes = memory, MemoryAvailable = true };
        }

        private static void ExpectIds(List<ProcessSample> actual, params int[] expected)
        {
            Check(actual.Count == expected.Length, "Unexpected ranked process count: " + actual.Count + ", expected " + expected.Length + ".");
            for (int i = 0; i < expected.Length; i++)
                Check(actual[i].Id == expected[i], "Unexpected process at rank " + i + ": " + actual[i].Id + ", expected " + expected[i] + ".");
        }

        private static void Check(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }
    }
}
