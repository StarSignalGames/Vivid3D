module Quests
enum QuestState
    Locked
    Active
    Done
end
class Quest
    float mut state = 0.0
    mut func setState(s)
        match s
            when QuestState.Locked
                state = 0.0
            when QuestState.Active
                state = 1.0
            when QuestState.Done
                state = 2.0
            else
                state = -1.0
        end
    end
    func describe()
        if state == 0.0
            return "locked"
        elif state == 1.0
            return "active"
        elif state == 2.0
            return "done"
        else
            return "?"
        end
    end
end
