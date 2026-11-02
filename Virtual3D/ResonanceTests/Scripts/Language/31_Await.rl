module Demo
# HOST feature — await needs engine scheduler; this test only loads.
func main()
    print("Await is HOST-only; parse/load ok")
    return 1
end
