module Node
virtual class NodeInteraction
    virtual func OnAttach()
    end
    virtual func OnDetach()
    end
    virtual func UpdateInteraction(dt)
    end
    virtual func Clicked()
    end
    virtual func DoubleClicked()
    end
    virtual func Used()
    end
    virtual func Entered()
    end
    virtual func Left()
    end
end
