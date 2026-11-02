module Dialog
enum Reply
    Greet
    Ask
    Leave
end
func line(r)
    match r
        when Reply.Greet
            return "Hello, traveler."
        when Reply.Ask
            return "The bridge is out."
        when Reply.Leave
            return "Farewell."
        else
            return "..."
    end
end
