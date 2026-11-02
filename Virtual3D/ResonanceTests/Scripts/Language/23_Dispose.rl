module Demo
class Handle
    float mut closed = 0.0
    mut func dispose()
        closed = 1.0
        print("disposed")
    end
end
func main()
    mut h = new Handle()
    h.dispose()
    return h.closed
end
