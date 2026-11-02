module Demo
func main()
    mut a = new Account()
    a.deposit(100.0)
    safeWithdraw(a, 40.0)
    safeWithdraw(a, 1000.0)
    print("balance", a.Balance)
    return a.Balance
end
