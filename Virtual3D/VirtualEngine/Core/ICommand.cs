namespace Virtual3D.Core
{
    public interface ICommand
    {
        string Description { get; }
        void Execute();
        void Undo();
    }
}
