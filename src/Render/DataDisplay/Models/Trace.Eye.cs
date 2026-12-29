using RfCore;

namespace CircuitRF.Render.DataDisplay;

public partial class Trace
{
    // A type change only calls BuildPath, without a DataSet. Keep the resolved windows
    // while dormant, but never hold them across an edit or a fresh source resolution.
    private EyeDiagram? _eye;
    internal bool IsEyeOverlay => _eye is not null;

    internal void ClearEyeOverlay()
    {
        if (_eye is null) return;
        _eye = null;
        ResetEyePaths();
    }

    internal void SetEyeData(EyeDiagram? eye, string error, PlotType type, FreqUnit unit)
    {
        ResetEyePaths();
        _eye = eye;
        if (eye is not null) BuildEyePath(eye, type, unit);
        else
        {
            InvalidSpecText = Expression;
            ExpressionError = error;
        }
    }

    private void ResetEyePaths()
    {
        Points.Clear();
        FamilyCurves.Clear();
        FamilyColumnWidths.Clear();
        FamilyAxisName = FamilyAxisUnit = null;
        _cubeXValues = _cubeRealValues = null;
        _cubeComplexValues = null;
        _cubeXLabels = null;
        _cubeIsScalar = false;
        CubeValueUnit = null;
        _cubeXAxisName = "";
        _cubeXUnit = null;
        _transformBaked = false;
    }

    private void BuildEyePath(EyeDiagram eye, PlotType type, FreqUnit unit)
    {
        if (!type.IsRect())
        {
            ResetEyePaths();
            ExpressionError = "eye(): use a rectangular plot.";
            InvalidSpecText = Expression;
            return;
        }
        ExpressionError = InvalidSpecText = null;
        if (FamilyCurves.Count == 0) eye.Bind(this, unit);
        else BuildFamilyPath(type, unit);
    }
}
