namespace DogSC.Core.Editor;

/// <summary>导出区间（输出时钟秒）；整片导出时不传。</summary>
public readonly record struct ExportTimeRange(double Start, double End)
{
    public bool IsValid => double.IsFinite(Start)
        && double.IsFinite(End)
        && End - Start > 0;
}
