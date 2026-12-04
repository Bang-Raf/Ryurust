using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;

namespace RyurustBench
{
    public sealed record BenchCaseResult(
        string Crate,
        string CaseName,
        bool ParityPassed,
        string ParityNote,
        double CSharpNs,
        double RustNs,
        double Speedup,
        string Recommendation);

    public static class BenchRunner
    {
        public static (double BestNs, double MedianNs) Measure(Action action, int innerIterations, int trials = 7, int warmupTrials = 2)
        {
            for (int w = 0; w < warmupTrials; w++)
            {
                for (int i = 0; i < innerIterations; i++)
                {
                    action();
                }
            }

            double[] samples = new double[trials];
            for (int t = 0; t < trials; t++)
            {
                long start = Stopwatch.GetTimestamp();
                for (int i = 0; i < innerIterations; i++)
                {
                    action();
                }
                double elapsedNs = Stopwatch.GetElapsedTime(start).TotalNanoseconds;
                samples[t] = elapsedNs / innerIterations;
            }

            Array.Sort(samples);
            return (samples[0], samples[trials / 2]);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void Consume<T>(T value)
        {
            _sink = value?.GetHashCode() ?? 0;
        }

        private static volatile int _sink;

        public static string FormatNs(double ns)
        {
            if (ns >= 1_000_000.0) return string.Format(CultureInfo.InvariantCulture, "{0:F2} ms", ns / 1_000_000.0);
            if (ns >= 1_000.0) return string.Format(CultureInfo.InvariantCulture, "{0:F2} us", ns / 1_000.0);
            return string.Format(CultureInfo.InvariantCulture, "{0:F1} ns", ns);
        }

        public static void PrintTable(List<BenchCaseResult> results)
        {
            Console.WriteLine();
            Console.WriteLine($"{"Crate",-26} | {"Case",-34} | {"Parity",-8} | {"C#",10} | {"Rust",10} | {"Speedup",9} | Note");
            Console.WriteLine(new string('-', 125));
            foreach (var r in results)
            {
                string parity = r.ParityPassed ? "PASS" : "FAIL";
                string speedup = r.RustNs > 0 && r.CSharpNs > 0 ? string.Format(CultureInfo.InvariantCulture, "{0:F2}x", r.CSharpNs / r.RustNs) : "N/A";
                Console.WriteLine($"{r.Crate,-26} | {r.CaseName,-34} | {parity,-8} | {FormatNs(r.CSharpNs),10} | {FormatNs(r.RustNs),10} | {speedup,9} | {r.ParityNote}");
            }
        }

        public static void WriteJson(string path, List<BenchCaseResult> results)
        {
            var sb = new StringBuilder();
            sb.AppendLine("[");
            for (int i = 0; i < results.Count; i++)
            {
                var r = results[i];
                string comma = i + 1 < results.Count ? "," : "";
                sb.AppendLine(string.Format(
                    CultureInfo.InvariantCulture,
                    "  {{\"crate\":\"{0}\",\"case\":\"{1}\",\"parity\":{2},\"note\":\"{3}\",\"csharpNs\":{4:F3},\"rustNs\":{5:F3},\"speedup\":{6:F3},\"recommendation\":\"{7}\"}}{8}",
                    Escape(r.Crate), Escape(r.CaseName), r.ParityPassed ? "true" : "false", Escape(r.ParityNote),
                    r.CSharpNs, r.RustNs, r.Speedup, Escape(r.Recommendation), comma));
            }
            sb.AppendLine("]");
            File.WriteAllText(path, sb.ToString());
        }

        private static string Escape(string s) => (s ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"");
    }
}
