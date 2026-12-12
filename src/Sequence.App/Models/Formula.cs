using System.Collections.Concurrent;
using System.Globalization;

namespace Sequence.App.Models;

public static class Formula
{
    private sealed record Context(TimelineClip Clip, string Property, double Local, double Value, int Depth);

    private static readonly ConcurrentDictionary<string, Func<Context, double>?> Compiled = new();

    [ThreadStatic]
    private static ProjectState? Scope;

    public static IDisposable Within(ProjectState Project)
    {
        ProjectState? Previous = Scope;
        Scope = Project;
        return new Restore(() => Scope = Previous);
    }

    private sealed class Restore(Action Undo) : IDisposable
    {
        public void Dispose() => Undo();
    }

    public static double Evaluate(string Code, TimelineClip Clip, string Property, double Local, double Value) => Evaluate(Code, new Context(Clip, Property, Local, Value, 0));

    private static double Evaluate(string Code, Context Context)
    {
        if (Context.Depth > 8 || Compiled.GetOrAdd(Code, Compile) is not { } Run)
        {
            return Context.Value;
        }

        double Result = Run(Context);
        return double.IsFinite(Result) ? Result : Context.Value;
    }

    public static string? Problem(string Code)
    {
        try
        {
            new Parser(Code).Parse();
            return null;
        }
        catch (FormatException Error)
        {
            return Error.Message;
        }
    }

    private static Func<Context, double>? Compile(string Code)
    {
        try
        {
            return new Parser(Code).Parse();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private sealed class Parser(string Code)
    {
        private int At;

        public Func<Context, double> Parse()
        {
            Func<Context, double> Result = Ternary();
            Skip();
            if (At < Code.Length)
            {
                throw new FormatException($"Unexpected '{Code[At]}' at {At + 1}");
            }

            return Result;
        }

        private Func<Context, double> Ternary()
        {
            Func<Context, double> Test = Comparison();
            if (!Take('?'))
            {
                return Test;
            }

            Func<Context, double> Yes = Ternary();
            Expect(':');
            Func<Context, double> No = Ternary();
            return Context => Test(Context) != 0 ? Yes(Context) : No(Context);
        }

        private Func<Context, double> Comparison()
        {
            Func<Context, double> Left = Sum();
            foreach (string Operator in new[] { "<=", ">=", "==", "!=", "<", ">" })
            {
                if (Take(Operator))
                {
                    Func<Context, double> Right = Sum();
                    return Operator switch
                    {
                        "<=" => Context => Left(Context) <= Right(Context) ? 1 : 0,
                        ">=" => Context => Left(Context) >= Right(Context) ? 1 : 0,
                        "==" => Context => Math.Abs(Left(Context) - Right(Context)) < 1e-9 ? 1 : 0,
                        "!=" => Context => Math.Abs(Left(Context) - Right(Context)) >= 1e-9 ? 1 : 0,
                        "<" => Context => Left(Context) < Right(Context) ? 1 : 0,
                        _ => Context => Left(Context) > Right(Context) ? 1 : 0
                    };
                }
            }

            return Left;
        }

        private Func<Context, double> Sum()
        {
            Func<Context, double> Left = Product();
            while (true)
            {
                if (Take('+'))
                {
                    Func<Context, double> Before = Left, Right = Product();
                    Left = Context => Before(Context) + Right(Context);
                }
                else if (Take('-'))
                {
                    Func<Context, double> Before = Left, Right = Product();
                    Left = Context => Before(Context) - Right(Context);
                }
                else
                {
                    return Left;
                }
            }
        }

        private Func<Context, double> Product()
        {
            Func<Context, double> Left = Power();
            while (true)
            {
                if (Take('*'))
                {
                    Func<Context, double> Before = Left, Right = Power();
                    Left = Context => Before(Context) * Right(Context);
                }
                else if (Take('/'))
                {
                    Func<Context, double> Before = Left, Right = Power();
                    Left = Context => Before(Context) / Right(Context);
                }
                else if (Take('%'))
                {
                    Func<Context, double> Before = Left, Right = Power();
                    Left = Context => Before(Context) % Right(Context);
                }
                else
                {
                    return Left;
                }
            }
        }

        private Func<Context, double> Power()
        {
            Func<Context, double> Base = Unary();
            if (!Take('^'))
            {
                return Base;
            }

            Func<Context, double> Exponent = Power();
            return Context => Math.Pow(Base(Context), Exponent(Context));
        }

        private Func<Context, double> Unary()
        {
            if (Take('-'))
            {
                Func<Context, double> Inner = Unary();
                return Context => -Inner(Context);
            }

            return Primary();
        }

        private Func<Context, double> Primary()
        {
            Skip();
            if (Take('('))
            {
                Func<Context, double> Inner = Ternary();
                Expect(')');
                return Inner;
            }

            if (At < Code.Length && (char.IsDigit(Code[At]) || Code[At] == '.'))
            {
                int Start = At;
                while (At < Code.Length && (char.IsDigit(Code[At]) || Code[At] == '.'))
                {
                    At++;
                }

                double Number = double.Parse(Code[Start..At], CultureInfo.InvariantCulture);
                return _ => Number;
            }

            string Name = Identifier();
            if (Name == "clip")
            {
                Expect('(');
                string Target = Text();
                Expect(')');
                Expect('.');
                string Member = Identifier();
                return Context => Other(Context, Scope?.EveryClip.FirstOrDefault(Clip => Clip.Name == Target), Member);
            }

            if (Name == "parent")
            {
                Expect('.');
                string Member = Identifier();
                return Context => Other(Context, Context.Clip.ParentId == Guid.Empty ? null : Scope?.EveryClip.FirstOrDefault(Clip => Clip.Id == Context.Clip.ParentId), Member);
            }

            if (Take('('))
            {
                List<Func<Context, double>> Arguments = [];
                if (!Take(')'))
                {
                    do
                    {
                        Arguments.Add(Ternary());
                    }
                    while (Take(','));
                    Expect(')');
                }

                return Call(Name, Arguments);
            }

            return Name switch
            {
                "value" => Context => Context.Value,
                "time" => Context => Context.Local,
                "frame" => Context => Math.Floor(Context.Local * (Scope?.FramesPerSecond ?? 30) + 1e-6),
                "fps" => _ => Scope?.FramesPerSecond ?? 30,
                "duration" => Context => Context.Clip.Duration,
                "pi" => _ => Math.PI,
                _ => throw new FormatException($"Sequence doesn't know '{Name}'. Try value, time, frame, fps, duration or pi.")
            };
        }

        private static double Other(Context Context, TimelineClip? Clip, string Member)
        {
            if (Clip is null || typeof(TimelineClip).GetProperty(Member)?.PropertyType != typeof(double))
            {
                return 0;
            }

            double Local = Context.Clip.Start + Context.Local - Clip.Start;
            double Static = Clip.Get(Member);
            double Keyed = Clip.Animation.Any(Key => Key.Property == Member) ? Curves.Interpolate(Clip.Animation.Where(Key => Key.Property == Member).OrderBy(Key => Key.Time).ToList(), Local) : Static;
            return Clip.Expressions.TryGetValue(Member, out string? Code) ? Evaluate(Code, new Context(Clip, Member, Local, Keyed, Context.Depth + 1)) : Keyed;
        }

        private static Func<Context, double> Call(string Name, List<Func<Context, double>> Arguments)
        {
            Func<Context, double> A(int Index) => Index < Arguments.Count ? Arguments[Index] : throw new FormatException($"{Name} needs {Index + 1} values");
            return Name switch
            {
                "sin" => Context => Math.Sin(A(0)(Context)),
                "cos" => Context => Math.Cos(A(0)(Context)),
                "tan" => Context => Math.Tan(A(0)(Context)),
                "atan2" => Context => Math.Atan2(A(0)(Context), A(1)(Context)),
                "abs" => Context => Math.Abs(A(0)(Context)),
                "sqrt" => Context => Math.Sqrt(A(0)(Context)),
                "exp" => Context => Math.Exp(A(0)(Context)),
                "log" => Context => Math.Log(A(0)(Context)),
                "floor" => Context => Math.Floor(A(0)(Context)),
                "ceil" => Context => Math.Ceiling(A(0)(Context)),
                "round" => Context => Math.Round(A(0)(Context)),
                "pow" => Context => Math.Pow(A(0)(Context), A(1)(Context)),
                "min" => Context => Math.Min(A(0)(Context), A(1)(Context)),
                "max" => Context => Math.Max(A(0)(Context), A(1)(Context)),
                "clamp" => Context => Math.Clamp(A(0)(Context), A(1)(Context), Math.Max(A(1)(Context), A(2)(Context))),
                "lerp" => Context => A(0)(Context) + (A(1)(Context) - A(0)(Context)) * A(2)(Context),
                "wiggle" => Context => Context.Value + Wiggle(Context, A(0)(Context), A(1)(Context)),
                "random" => Context => Noise(Seed(Context) + A(0)(Context)),
                _ => throw new FormatException($"Sequence doesn't have a {Name} function")
            };
        }

        private static double Seed(Context Context) => (Context.Clip.Id.GetHashCode() ^ Context.Property.GetHashCode()) & 0xFFFF;

        private static double Noise(double Seed) => Math.Abs(Math.Sin(Seed * 12.9898) * 43758.5453) % 1;

        private static double Wiggle(Context Context, double Frequency, double Amount)
        {
            double Seed = Context.Clip.Id.GetHashCode() ^ Context.Property.GetHashCode();
            double Time = Context.Local * Frequency * 2 * Math.PI;
            return Amount * (0.5 * Math.Sin(Time + Noise(Seed) * 6.28) + 0.3 * Math.Sin(Time * 1.73 + Noise(Seed + 1) * 6.28) + 0.2 * Math.Sin(Time * 2.71 + Noise(Seed + 2) * 6.28));
        }

        private string Identifier()
        {
            Skip();
            int Start = At;
            while (At < Code.Length && (char.IsLetterOrDigit(Code[At]) || Code[At] == '_'))
            {
                At++;
            }

            return At == Start ? throw new FormatException(At < Code.Length ? $"Unexpected '{Code[At]}' at {At + 1}" : "The expression ends too early") : Code[Start..At];
        }

        private string Text()
        {
            Skip();
            char Quote = At < Code.Length ? Code[At] : '\0';
            if (Quote is not '"' and not '\'')
            {
                throw new FormatException("Put the clip's name in quotes, like clip(\"Logo\")");
            }

            int End = Code.IndexOf(Quote, At + 1);
            if (End < 0)
            {
                throw new FormatException("A quote isn't closed");
            }

            string Result = Code[(At + 1)..End];
            At = End + 1;
            return Result;
        }

        private void Skip()
        {
            while (At < Code.Length && char.IsWhiteSpace(Code[At]))
            {
                At++;
            }
        }

        private bool Take(char Symbol)
        {
            Skip();
            if (At < Code.Length && Code[At] == Symbol && !(Symbol is '<' or '>' or '=' or '!' && At + 1 < Code.Length && Code[At + 1] == '='))
            {
                At++;
                return true;
            }

            return false;
        }

        private bool Take(string Symbol)
        {
            Skip();
            if (string.CompareOrdinal(Code, At, Symbol, 0, Symbol.Length) == 0 && (Symbol.Length > 1 || !(At + 1 < Code.Length && Code[At + 1] == '=')))
            {
                At += Symbol.Length;
                return true;
            }

            return false;
        }

        private void Expect(char Symbol)
        {
            if (!Take(Symbol))
            {
                throw new FormatException($"Expected '{Symbol}'{(At < Code.Length ? $" at {At + 1}" : " at the end")}");
            }
        }
    }
}
