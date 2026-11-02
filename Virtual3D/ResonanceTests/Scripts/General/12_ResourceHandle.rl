module Demo
func main()
    mut h = new Handle()
    h.acquire()
    h.use()
    h.use()
    h.dispose()
    return h.uses
end
