module Demo
func main()
    mut a = makeMember("Ada", 10.0)
    mut b = makeMember("Bob", 7.0)
    mut c = makeMember("Cy", 12.0)
    print(a.name, b.name, c.name)
    print("power", totalPower(a, b, c))
    return totalPower(a, b, c)
end
