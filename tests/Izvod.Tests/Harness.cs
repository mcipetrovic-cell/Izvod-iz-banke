using System.Diagnostics;
using System.Reflection;
using System.Text;

namespace Izvod.Tests;

[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute
{
    public string Description { get; }
    public TestAttribute(string description = "") => Description = description;
}

public sealed class AssertException : Exception
{
    public AssertException(string m) : base(m) { }
}

public static class Assert
{
    public static void True(bool cond, string what = "услов") { if (!cond) throw new AssertException($"Очекивано тачно: {what}"); }
    public static void False(bool cond, string what = "услов") { if (cond) throw new AssertException($"Очекивано нетачно: {what}"); }
    public static void Equal<T>(T expected, T actual, string what = "вредност")
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new AssertException($"{what}: очекивано <{expected}>, добијено <{actual}>");
    }
    public static void NotNull(object? o, string what = "вредност") { if (o is null) throw new AssertException($"{what} је null"); }
    public static void Null(object? o, string what = "вредност") { if (o is not null) throw new AssertException($"{what} није null: {o}"); }
    public static T Throws<T>(Action a) where T : Exception
    {
        try { a(); }
        catch (T ex) { return ex; }
        catch (Exception ex) { throw new AssertException($"Очекиван {typeof(T).Name}, добијен {ex.GetType().Name}: {ex.Message}"); }
        throw new AssertException($"Очекиван изузетак {typeof(T).Name}");
    }
}

public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var tests = typeof(Program).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                .Select(m => (t, m, a: m.GetCustomAttribute<TestAttribute>())))
            .Where(x => x.a is not null)
            .OrderBy(x => x.t.Name).ThenBy(x => x.m.MetadataToken)
            .ToList();

        var report = new StringBuilder();
        report.AppendLine("| Резултат | Тест | Опис | Напомена |");
        report.AppendLine("|---|---|---|---|");
        int pass = 0, fail = 0;
        foreach (var (type, method, attr) in tests)
        {
            var name = $"{type.Name}.{method.Name}";
            var sw = Stopwatch.StartNew();
            string? error = null;
            try
            {
                var target = method.IsStatic ? null : Activator.CreateInstance(type);
                var r = method.Invoke(target, null);
                if (r is Task task) await task;
            }
            catch (Exception ex)
            {
                var e = ex is TargetInvocationException { InnerException: not null } tie ? tie.InnerException! : ex;
                error = e is AssertException ? e.Message : e.ToString();
            }
            sw.Stop();
            if (error is null) { pass++; Console.WriteLine($"PASS  {name} ({sw.ElapsedMilliseconds} ms)"); }
            else { fail++; Console.WriteLine($"FAIL  {name}: {error}"); }
            report.AppendLine($"| {(error is null ? "✅ PASS" : "❌ FAIL")} | `{name}` | {attr!.Description} | {(error ?? "").Replace("|", "/").Replace("\n", " ").Replace("\r", "")} |");
        }
        Console.WriteLine($"\nУкупно: {pass + fail}, успешно: {pass}, неуспешно: {fail}");
        report.Insert(0, $"Укупно: {pass + fail}, успешно: {pass}, неуспешно: {fail}\n\n");
        if (args.Length > 0) File.WriteAllText(args[0], report.ToString(), Encoding.UTF8);
        return fail == 0 ? 0 : 1;
    }
}
