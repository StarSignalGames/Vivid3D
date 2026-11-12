module Demo
# List (mutable) + Array (fixed) + indexing + Count
func main()
    mut L = [1.0, 2.0, 3.0]
    L.add(4.0)
    L.push(5.0)
    mut A = new Array(10.0, 20.0, 30.0)
    mut sized = new Array(3)
    sized[0] = 7.0
    sized[1] = 8.0
    sized[2] = 9.0

    mut s = L[0] + L[4] + A[1] + sized[2]
    print("list", L.Count, "array", A.Count, "sum", s, "isArray", A.IsArray)
    return s
end
