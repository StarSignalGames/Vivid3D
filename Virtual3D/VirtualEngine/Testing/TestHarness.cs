using System;
using System.Collections.Generic;

namespace Virtual3D.Testing;

/// <summary>Thrown by <see cref="Check"/> when a compliance expectation is not met.</summary>
public sealed class TestFailure : Exception
{
    public TestFailure(string message) : base(message) { }
}

/// <summary>One named test or benchmark. Shared by every test project.</summary>
public sealed class TestCase
{
    public required string Area { get; init; }
    public required string Name { get; init; }
    public required Action Run { get; init; }
    /// <summary>True for tests that save a screenshot and need a person to look at it.</summary>
    public bool Visual { get; init; }
}

/// <summary>Compliance expectations. A failed check throws <see cref="TestFailure"/>.</summary>
public static class Check
{
    public static void That(bool condition, string message)
    {
        if (!condition)
            throw new TestFailure(message);
    }

    public static void Equal<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new TestFailure($"{message} (expected {expected}, got {actual})");
    }

    public static void SequenceEqual(byte[] expected, byte[] actual, string message)
    {
        if (expected.Length != actual.Length)
            throw new TestFailure($"{message} (length {expected.Length} vs {actual.Length})");
        for (int i = 0; i < expected.Length; i++)
        {
            if (expected[i] != actual[i])
                throw new TestFailure($"{message} (first difference at byte {i}: expected {expected[i]}, got {actual[i]})");
        }
    }
}