using System.Numerics;

namespace Shone.Html5;

internal sealed partial class CssCascade
{
    private MediaViewport _viewport;
    private float _rootFont = 16, _rootLine = 20;
    private bool _relativeLengths, _usesViewport;
    private List<Formula>? _formulas;
    private Dictionary<Formula, int>? _formulaIds;

    // The embedded host supplies one CSS viewport, with horizontal writing mode.
    private static bool ViewportUnit(ref ReadOnlySpan<char> token, out Unit unit)
    {
        int start = token.LastIndexOf('v');
        unit = start < 1 ? Unit.Px : token[start..] switch
        {
            "vw" or "vi" => Unit.Vw, "vh" or "vb" => Unit.Vh,
            "vmin" => Unit.Vmin, "vmax" => Unit.Vmax, _ => Unit.Px
        };
        if (unit == Unit.Px) return false;
        if (token[start - 1] is 's' or 'l' or 'd') start--;
        token = token[..start];
        return true;
    }

    // Keep percentages unresolved until the containing size is known. Compile arithmetic
    // once per declaration, so neither matching siblings nor resizing reparses the text.
    private readonly record struct Term(Vector4 Lengths, Vector4 View, bool Scalar = false, float Container = 0,
        Vector3 Lines = default, float Intrinsic = 0)
    {
        internal Term Scale(float factor) => new(Lengths * factor, View * factor, Scalar, Container * factor,
            Lines * factor, Intrinsic * factor);
        internal float Pixels(float em, float rem, MediaViewport viewport, float container, float line, float rootLine, float cap) =>
            Container * container / 100 + Lines.X * line + Lines.Y * rootLine + Lines.Z * cap +
            Lengths.X + Lengths.Y * em + Lengths.Z * rem +
            Vector4.Dot(View, new(viewport.Width, viewport.Height, Math.Min(viewport.Width, viewport.Height),
                Math.Max(viewport.Width, viewport.Height))) / 100;
        internal bool Valid => Lengths.LengthSquared() <= 1e16f && View.LengthSquared() <= 1e16f &&
            Math.Abs(Container) <= 1e8f && Lines.LengthSquared() <= 1e16f && Math.Abs(Intrinsic) <= 1e8f;
        internal bool PurePercent => Lengths.X == 0 && Lengths.Y == 0 && Lengths.Z == 0 &&
            View == default && Container == 0 && Lines == default;
    }

    private readonly record struct Formula(Term Value, Term Min, Term Max, bool Clamp, bool Minimum, bool Maximum,
        Unit Basis);

    // The local "size" identifier is a length. Numeric bases substitute a
    // regular term. An intrinsic basis is resolved by the formatting context.
    private static bool CalculateSize(ReadOnlySpan<char> text, Property key, CssCascade? owner, out Declaration result)
    {
        result = default;
        if (text.Length > 512 || !text.EndsWith(")")) return false;
        var args = text[10..^1];
        int comma = FindTopLevel(args, ",");
        if (comma >= args.Length) return false;
        var basis = args[..comma].Trim();
        var calculation = args[(comma + 1)..].Trim();
        Unit unit = basis switch
        {
            "auto" => Unit.Auto, "min-content" => Unit.MinContent, "max-content" => Unit.MaxContent,
            "fit-content" => Unit.FitContent, _ => Unit.Px
        };
        Term? size = null;
        if (unit != Unit.Px) size = new Term(default, default, Intrinsic: 1);
        else if (basis is not "any")
        {
            if (!Sum(ref basis, 0, out var term) || term.Scalar || !basis.IsEmpty) return false;
            size = term;
        }
        return Expression(calculation, key, owner, out result, true, unit, size);
    }

    private static bool Expression(ReadOnlySpan<char> text, Property key, CssCascade? owner, out Declaration result,
        bool calculation = false, Unit basis = Unit.Px, Term? size = null)
    {
        result = default;
        bool clamp = text.StartsWith("clamp(");
        bool min = text.StartsWith("min("), max = text.StartsWith("max(");
        if (!calculation || clamp || min || max)
        {
            if (text.IsEmpty || text[^1] != ')') return false;
            text = text[(clamp ? 6 : min || max ? 4 : 5)..^1];
        }
        Term low = default, high = default;
        if (clamp && (!Sum(ref text, 0, out low, size) || !Take(ref text, ','))) return false;
        if (!Sum(ref text, 0, out var main, size)) return false;
        if ((clamp || min || max) && (!Take(ref text, ',') || !Sum(ref text, 0, out high, size))) return false;
        if (!text.IsEmpty || main.Scalar || low.Scalar || high.Scalar) return false;
        if ((min || max) && main.Intrinsic == 0 && high.Intrinsic != 0) (main, high) = (high, main);
        // BoxSize keeps one coefficient and two constant limits. Never accept
        // a formula needing an additional unresolved basis or moving limits.
        if (low.Intrinsic != 0 || high.Intrinsic != 0) return false;
        if (main.Intrinsic == 0) basis = Unit.Px;
        if (main.Lengths.W != 0 || low.Lengths.W != 0 || high.Lengths.W != 0)
        {
            if (main.Intrinsic != 0) return false;
            if (key is not (Property.FontSize or Property.LineHeight))
            {
                if (key is not (Property.Width or Property.Height or >= Property.MinWidth and <= Property.MaxHeight
                    or >= Property.Top and <= Property.Left or Property.TextIndent or Property.Vertical)) return false;
                if (!Clampable(main, low, high, clamp, min, max)) return false;
            }
        }
        if (owner == null) return true;
        return owner.StoreExpression(main, low, high, clamp, min, max, out result, basis);
    }

    private bool StoreExpression(Term main, Term low, Term high, bool clamp, bool min, bool max, out Declaration result,
        Unit basis = Unit.Px)
    {
        result = default;
        var formula = new Formula(main, low, high, clamp, min, max, basis);
        if (main.Container != 0 || low.Container != 0 || high.Container != 0) UsesContainers = _usesViewport = true;
        _formulas ??= [];
        _formulaIds ??= [];
        if (!_formulaIds.TryGetValue(formula, out int index))
        {
            Require(_formulas.Count < 32768);
            _formulaIds.Add(formula, index = _formulas.Count);
            _formulas.Add(formula);
        }
        _usesViewport |= main.View != default || low.View != default || high.View != default;
        result = new() { Unit = Unit.Expression, Number = index };
        return true;
    }

    private static bool Sum(ref ReadOnlySpan<char> text, int depth, out Term value, Term? size = null)
    {
        value = default;
        if (depth > 16 || !Product(ref text, depth, out value, size)) return false;
        while (!text.IsEmpty)
        {
            bool spaced = char.IsWhiteSpace(text[0]);
            text = text.TrimStart();
            if (text.IsEmpty || text[0] is not ('+' or '-')) break;
            if (!spaced || text.Length < 2 || !char.IsWhiteSpace(text[1])) return false;
            float sign = text[0] == '+' ? 1 : -1;
            text = text[1..];
            if (!Product(ref text, depth, out var rhs, size) || value.Scalar != rhs.Scalar) return false;
            value = new(value.Lengths + rhs.Lengths * sign, value.View + rhs.View * sign, value.Scalar,
                value.Container + rhs.Container * sign, value.Lines + rhs.Lines * sign, value.Intrinsic + rhs.Intrinsic * sign);
            if (!value.Valid) return false;
        }
        return true;
    }

    private static bool Product(ref ReadOnlySpan<char> text, int depth, out Term value, Term? size)
    {
        if (!Factor(ref text, depth, out value, size)) return false;
        while (true)
        {
            var rest = text.TrimStart();
            if (rest.IsEmpty || rest[0] is not ('*' or '/')) return true;
            bool divide = rest[0] == '/';
            text = rest[1..];
            if (!Factor(ref text, depth, out var rhs, size)) return false;
            if (divide && (!rhs.Scalar || rhs.Lengths.X == 0)) return false;
            if (!rhs.Scalar && !value.Scalar) return false;
            value = rhs.Scalar ? value.Scale(divide ? 1 / rhs.Lengths.X : rhs.Lengths.X) : rhs.Scale(value.Lengths.X);
            if (!value.Valid) return false;
        }
    }

    private static bool Factor(ref ReadOnlySpan<char> text, int depth, out Term value, Term? size)
    {
        value = default;
        text = text.TrimStart();
        if (text.StartsWith("pow(") || text.StartsWith("sqrt(") || text.StartsWith("sin(") ||
            text.StartsWith("tan(") || text.StartsWith("cos("))
        {
            int open = text.IndexOf('(');
            var name = text[..open];
            text = text[(open + 1)..].TrimStart();
            float number;
            if (name is "sin" or "cos" or "tan")
            {
                int close = text.IndexOf(')');
                if (close < 0) return false;
                var argument = text[..close].Trim();
                if (!Number(argument, out var radians) && !RotationAngle(argument, out radians)) return false;
                number = name is "sin" ? MathF.Sin(radians) : name is "cos" ? MathF.Cos(radians) : MathF.Tan(radians);
                text = text[(close + 1)..];
            }
            else
            {
                if (!Sum(ref text, depth + 1, out var x) || !x.Scalar) return false;
                if (name is "sqrt") number = MathF.Sqrt(x.Lengths.X);
                else
                {
                    if (!Take(ref text, ',') || !Sum(ref text, depth + 1, out var y) || !y.Scalar) return false;
                    number = MathF.Pow(x.Lengths.X, y.Lengths.X);
                }
                if (!Take(ref text, ')')) return false;
            }
            value = new(Vector4.UnitX * number, default, true);
            return value.Valid;
        }
        if (text.StartsWith("calc(")) text = text[4..];
        if (Take(ref text, '(')) return Sum(ref text, depth + 1, out value, size) && Take(ref text, ')');
        int n = text.IndexOfAny(" \t\n\r\f*/,)");
        if (n < 0) n = text.Length;
        var token = text[..n];
        text = text[n..];
        if (token is "size" && size.HasValue)
        {
            value = size.Value;
            return true;
        }
        if (Number(token, out float scalar))
        {
            value = new(Vector4.UnitX * scalar, default, true);
            return true;
        }
        if (!Length(token, Property.Left, out var d)) return false;
        value = d.Unit switch
        {
            Unit.Px => new(Vector4.UnitX * d.Number, default),
            Unit.Em => new(Vector4.UnitY * d.Number, default),
            Unit.Rem => new(Vector4.UnitZ * d.Number, default),
            Unit.Lh => new(default, default, Lines: Vector3.UnitX * d.Number),
            Unit.Rlh => new(default, default, Lines: Vector3.UnitY * d.Number),
            Unit.Cap => new(default, default, Lines: Vector3.UnitZ * d.Number),
            Unit.Fraction => new(Vector4.UnitW * d.Number, default),
            Unit.Cqi => new(default, default, Container: d.Number),
            Unit.Vw => new(default, Vector4.UnitX * d.Number),
            Unit.Vh => new(default, Vector4.UnitY * d.Number),
            Unit.Vmin => new(default, Vector4.UnitZ * d.Number),
            Unit.Vmax => new(default, Vector4.UnitW * d.Number),
            _ => default
        };
        return d.Unit != Unit.Auto;
    }

    // A min/max/clamp with a percentage can stay piecewise linear when all
    // percentage terms share one coefficient, or when a two-argument min/max
    // compares a constant against one percentage term.
    private static bool Clampable(Term main, Term low, Term high, bool clamp, bool min, bool max)
    {
        float mainPercent = main.Lengths.W, lowPercent = clamp ? low.Lengths.W : 0,
            highPercent = clamp || min || max ? high.Lengths.W : 0;
        if (mainPercent != 0)
        {
            if (lowPercent == 0 && highPercent == 0) return true;
            if ((min || max) && highPercent == mainPercent) return true;
            if (clamp && lowPercent == mainPercent && highPercent == mainPercent) return true;
            if (main.PurePercent && (!clamp || low.PurePercent && high.PurePercent) &&
                (!min && !max || high.PurePercent)) return true;
            return false;
        }
        return !clamp && (min || max) && highPercent != 0;

    }

    internal Func<FontFamilyList?, GenericFamily, int, AwAUI.Graphics.Text.FontStyle, float>? CapRatio;

    private bool NeedsCap(in Declaration d)
    {
        if (d.Unit != Unit.Expression) return d.Unit == Unit.Cap;
        var formula = _formulas![(int)d.Number];
        return formula.Value.Lines.Z != 0 || formula.Min.Lines.Z != 0 || formula.Max.Lines.Z != 0;
    }

    private void ResolveLength(ref Declaration value, float em, float rem, float line, float rootLine, float cap)
    {
        if (value.Unit is < Unit.Rem or Unit.FractionClamp) return;
        float px;
        if (value.Unit == Unit.Expression)
        {
            var formula = _formulas![(int)value.Number];
            float container = formula.Value.Container != 0 || formula.Min.Container != 0 || formula.Max.Container != 0
                ? ContainerWidth(_element, null) ?? _viewport.Width : 0;
            float Eval(Term t) => t.Pixels(em, rem, _viewport, container, line, rootLine, cap) + t.Lengths.W * em;
            if (formula.Value.Intrinsic != 0)
            {
                value.Unit = formula.Basis;
                value.Number = formula.Value.Intrinsic;
                value.Y = Eval(formula.Value);
                value.FractionX = Math.Max(0, formula.Clamp ? Eval(formula.Min) : formula.Maximum ? Eval(formula.Max) : 0);
                value.FractionY = Math.Max(value.FractionX, formula.Clamp || formula.Minimum ? Eval(formula.Max) : float.PositiveInfinity);
                return;
            }
            if ((formula.Value.Lengths.W != 0 || formula.Min.Lengths.W != 0 || formula.Max.Lengths.W != 0) &&
                value.Key is not (Property.FontSize or Property.LineHeight))
            {
                float Constant(Term t) => t.Pixels(em, rem, _viewport, container, line, rootLine, cap);
                float mainPercent = formula.Value.Lengths.W;
                float lower = float.NegativeInfinity, upper = float.PositiveInfinity, offset, percent;
                if (mainPercent != 0)
                {
                    offset = Constant(formula.Value);
                    percent = mainPercent;
                    bool purePercent = formula.Value.PurePercent &&
                        (!formula.Clamp || formula.Min.PurePercent && formula.Max.PurePercent) &&
                        (!(formula.Minimum || formula.Maximum) || formula.Max.PurePercent);
                    if (purePercent)
                    {
                        percent = formula.Clamp
                            ? Math.Max(formula.Min.Lengths.W, Math.Min(mainPercent, formula.Max.Lengths.W))
                            : formula.Minimum ? Math.Min(mainPercent, formula.Max.Lengths.W)
                            : formula.Maximum ? Math.Max(mainPercent, formula.Max.Lengths.W) : mainPercent;
                        offset = 0;
                    }
                    else if (formula.Clamp)
                    {
                        float min = Constant(formula.Min), preferred = Constant(formula.Value), max = Constant(formula.Max);
                        if (formula.Min.Lengths.W == mainPercent && formula.Max.Lengths.W == mainPercent)
                            offset = min > max ? min : Math.Max(min, Math.Min(preferred, max));
                        else if (formula.Min.Lengths.W == 0 && formula.Max.Lengths.W == 0)
                        {
                            if (min > max)
                            {
                                value.Unit = Unit.Px;
                                value.Number = min;
                                return;
                            }
                            lower = min;
                            upper = max;
                        }
                    }
                    else if (formula.Minimum || formula.Maximum)
                    {
                        if (formula.Max.Lengths.W == mainPercent)
                            offset = formula.Minimum ? Math.Min(offset, Constant(formula.Max)) : Math.Max(offset, Constant(formula.Max));
                        else if (formula.Minimum) upper = Constant(formula.Max);
                        else lower = Constant(formula.Max);
                    }
                }
                else if ((formula.Minimum || formula.Maximum) && formula.Max.Lengths.W != 0)
                {
                    percent = formula.Max.Lengths.W;
                    offset = Constant(formula.Max);
                    float constant = Constant(formula.Value);
                    if (formula.Minimum) upper = constant; else lower = constant;
                }
                else
                {
                    percent = 0;
                    offset = 0;
                }
                if (percent == 0) return;
                value.Unit = Unit.FractionClamp;
                value.Number = percent;
                value.Y = offset;
                value.FractionX = lower;
                value.FractionY = upper;
                return;
            }
            px = Eval(formula.Value);
            if (formula.Minimum) px = Math.Min(px, Eval(formula.Max));
            if (formula.Maximum) px = Math.Max(px, Eval(formula.Max));
            if (formula.Clamp) px = Math.Max(Eval(formula.Min), Math.Min(px, Eval(formula.Max)));
            if (value.Key is not (>= Property.MarginTop and <= Property.MarginLeft or >= Property.Top and <= Property.Left or Property.TextIndent or Property.Vertical))
                px = Math.Max(0, px);
        }
        else if (value.Unit == Unit.Cap) px = value.Number * cap;
        else if (value.Unit is Unit.Lh or Unit.Rlh)
            px = value.Number * (value.Unit == Unit.Lh ? line : rootLine);
        else
        {
            px = value.Unit == Unit.Rem ? value.Number * rem : value.Number * (value.Unit switch
            {
                Unit.Cqi => ContainerWidth(_element, null) ?? _viewport.Width,
                Unit.Vw => _viewport.Width, Unit.Vh => _viewport.Height,
                Unit.Vmin => Math.Min(_viewport.Width, _viewport.Height),
                _ => Math.Max(_viewport.Width, _viewport.Height)
            }) / 100;
        }
        value.Unit = Unit.Px;
        value.Number = Math.Clamp(px, -16_777_216, 16_777_216);
    }
}
