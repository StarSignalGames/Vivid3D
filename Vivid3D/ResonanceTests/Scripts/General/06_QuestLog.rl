module Demo
func main()
    mut q = new Quest()
    q.setState(QuestState.Active)
    print(q.describe())
    q.setState(QuestState.Done)
    print(q.describe())
    return q.state
end
