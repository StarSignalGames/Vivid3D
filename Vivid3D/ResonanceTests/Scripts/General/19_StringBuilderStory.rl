module Demo
func main()
    mut s = "Once"
    s = s + " upon"
    s = s + " a time"
    mut hero = "Ada"
    if hero != null
        s = s + ", " + hero + " adventured."
    end
    print(s)
    return 1
end
