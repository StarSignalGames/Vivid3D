using System;
using Virtual3D.World;

/// <summary>
/// Sample project custom event. Appears under Action Type → Custom Event in the Event Editor.
/// </summary>
public class PrintMessageEvent : CustomEvent
{
    public string Message { get; set; } = "Hello from Custom Event";

    public bool LogToConsole { get; set; } = true;

    public override void Execute(CustomEventContext context)
    {
        if (LogToConsole)
            Console.WriteLine($"[PrintMessageEvent] {Message}");
    }
}
