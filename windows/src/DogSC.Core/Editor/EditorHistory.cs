namespace DogSC.Core.Editor;

/// <summary>
/// 编辑器撤销栈。一次已提交的编辑就是一份快照；
/// 在撤销状态下提交新编辑会丢弃重做分支。
/// </summary>
public sealed class EditorHistory<T>
    where T : notnull
{
    private readonly List<T> _states = [];
    private int _index = -1;

    public EditorHistory(int capacity = 100)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        Capacity = capacity;
    }

    public int Capacity { get; }

    public bool CanUndo => _index > 0;

    public bool CanRedo => _index >= 0 && _index < _states.Count - 1;

    public T Current =>
        _index >= 0
            ? _states[_index]
            : throw new InvalidOperationException("撤销栈尚未初始化。");

    public void Reset(T state)
    {
        _states.Clear();
        _states.Add(state);
        _index = 0;
    }

    /// <summary>记录一份新快照；与当前状态相同则不重复入栈。</summary>
    public bool Record(T state)
    {
        if (_index < 0)
        {
            Reset(state);
            return true;
        }

        if (EqualityComparer<T>.Default.Equals(_states[_index], state))
        {
            return false;
        }

        if (_index < _states.Count - 1)
        {
            _states.RemoveRange(_index + 1, _states.Count - _index - 1);
        }

        _states.Add(state);
        _index = _states.Count - 1;
        while (_states.Count > Capacity)
        {
            _states.RemoveAt(0);
            _index--;
        }

        return true;
    }

    public T Undo()
    {
        if (!CanUndo)
        {
            return Current;
        }

        _index--;
        return _states[_index];
    }

    public T Redo()
    {
        if (!CanRedo)
        {
            return Current;
        }

        _index++;
        return _states[_index];
    }
}
