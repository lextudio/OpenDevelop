using System;
using System.Linq;

namespace DebugTestApp
{
    internal static class Program
    {
        static void Main()
        {
            var greeting = "Hello, Debugger!";
            var xml = "<root><item>visualizer</item></root>";
            var numbers = new[] { 7, 11 };
            var answer = 42;
            var doubled = numbers.Select(n =>
            {
                var twice = n * 2;
                return twice;
            }).ToArray();
            var message = ComputeGreeting("World");
            Console.WriteLine(message);
            Console.WriteLine(greeting);
            Console.WriteLine(xml);
            Console.WriteLine(numbers.Length);
            Console.WriteLine(answer);
            Console.WriteLine(doubled.Length);
            // Shows in the Debug output whether a debugger is attached.
            Console.WriteLine("Debugger.IsAttached=" + System.Diagnostics.Debugger.IsAttached);
            Console.WriteLine(Add(Twice(1), Twice(2)));
            RunWorkers();
            ShowCollections();
            RunTasks();
        }

        // Async methods that wait for one another, and a task that runs on a pool thread, for the Tasks window.
        static void RunTasks()
        {
            var gate = new System.Threading.Tasks.TaskCompletionSource();
            using var running = new System.Threading.ManualResetEventSlim();
            using var release = new System.Threading.ManualResetEventSlim();
            var chain = OuterAsync(gate.Task);
            var busy = System.Threading.Tasks.Task.Run(() => Spin(running, release));
            running.Wait();
            Console.WriteLine("Tasks started");
            release.Set();
            gate.SetResult();
            System.Threading.Tasks.Task.WaitAll(chain, busy);
        }

        static async System.Threading.Tasks.Task OuterAsync(System.Threading.Tasks.Task gate)
        {
            await InnerAsync(gate);
        }

        static async System.Threading.Tasks.Task InnerAsync(System.Threading.Tasks.Task gate)
        {
            await gate;
        }

        static void Spin(System.Threading.ManualResetEventSlim running, System.Threading.ManualResetEventSlim release)
        {
            running.Set();
            release.Wait();
        }

        // A long array and a query, for the ranges and the Results row of the Locals window.
        static void ShowCollections()
        {
            var many = Enumerable.Range(0, 250).ToArray();
            var odd = many.Where(n => n % 2 == 1);
            var people = new[] { System.Collections.Generic.KeyValuePair.Create("Ada", 36), System.Collections.Generic.KeyValuePair.Create("Linus, Jr.", 54) };
            Console.WriteLine(many.Length + odd.Count());
        }

        // Two threads in the same call while the main thread is here.
        static void RunWorkers()
        {
            using var started = new System.Threading.CountdownEvent(2);
            using var finish = new System.Threading.ManualResetEventSlim();
            var workers = new[] { 1, 2 }.Select(number => new System.Threading.Thread(() => WaitFor(started, finish, number)) { Name = "worker " + number }).ToArray();
            foreach (var worker in workers) worker.Start();
            started.Wait();
            finish.Set();
            foreach (var worker in workers) worker.Join();
        }

        static void WaitFor(System.Threading.CountdownEvent started, System.Threading.ManualResetEventSlim finish, int number)
        {
            started.Signal();
            finish.Wait();
        }

        static int Add(int left, int right)
        {
            return left + right;
        }

        static int Twice(int value)
        {
            return value * 2;
        }

        static string ComputeGreeting(string name)
        {
            var result = $"Hello, {name}!";
            return result;
        }
    }
}
