module Bank
class Account
    float mut _bal = 0.0
    property float Balance
        get
            return _bal
        end
        mut set
            _bal = value
        end
    end
    mut func deposit(n)
        when n > 0.0
        _bal = _bal + n
    end
    mut func withdraw(n)
        when n > 0.0
        when _bal >= n
        _bal = _bal - n
    end
end
func safeWithdraw(a, n)
    try
        a.withdraw(n)
        return 1
    catch e
        print("blocked", e)
        return 0
    end
end
