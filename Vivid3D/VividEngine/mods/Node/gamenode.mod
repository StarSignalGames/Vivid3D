module Node
virtual class GameNode
    virtual func OnInit()
    end
    virtual func OnPlacedInEditor()
    end
    virtual func OnPlay()
    end
    virtual func OnStop()
    end
    virtual func OnUpdate(dt)
    end
end
