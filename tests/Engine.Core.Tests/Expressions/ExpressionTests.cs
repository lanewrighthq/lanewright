using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using Engine.Core.Expressions;
using Engine.Expressions;

namespace Engine.Core.Tests.Expressions;

public class ExpressionTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static object? Eval(string src, JsonObject? vars = null) =>
        new ExpressionCompiler().Compile(src).Evaluate(new(vars ?? [], Now));

    private static JsonObject Json(string json) => JsonNode.Parse(json)!.AsObject();

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("10 % 4", 2)]
    [InlineData("-2 + 5", 3)]
    [InlineData("2 - 3 - 1", -2)]
    [InlineData("100 / 10 / 5", 2)]
    [InlineData("2 + 3 * 4 - 6 / 2", 11)]
    [InlineData("-2 * 3", -6)]
    [InlineData("- -2", 2)]
    public void Arithmetic(string src, int expected) => Assert.Equal((decimal)expected, Eval(src));

    [Theory]
    [InlineData("true || false && false", true)]
    [InlineData("false && false || true", true)]
    [InlineData("1 < 2 == true", true)]
    [InlineData("false == 1 > 2", true)]
    [InlineData("1 + 1 < 3", true)]
    [InlineData("!false && false", false)]
    [InlineData("!!true", true)]
    [InlineData("!(1 == 1)", false)]
    public void Operator_precedence(string src, bool expected) => Assert.Equal((object)expected, Eval(src));

    [Fact]
    public void Decimal_has_no_float_error() => Assert.Equal((object)true, Eval("0.1 + 0.2 == 0.3"));

    [Fact]
    public void Json_numbers_are_decimal() =>
        Assert.Equal((object)true, Eval("amount > 1000", new() { ["amount"] = 1000.01 }));

    [Fact]
    public void Logical_and_string_compare() => Assert.Equal(
        (object)true,
        Eval("amount > 1000 && department == \"IT\"", new() { ["amount"] = 1500, ["department"] = "IT" }));

    [Fact]
    public void Member_access() =>
        Assert.Equal(42m, Eval("order.total", new() { ["order"] = new JsonObject { ["total"] = 42 } }));

    [Fact]
    public void Missing_variable_is_null() => Assert.Equal((object)true, Eval("missing == null"));

    [Theory]
    [InlineData("order.missing")]
    [InlineData("missing.field.deeper")]
    [InlineData("order.total.deeper")]
    [InlineData("order.nothing")]
    [InlineData("nothing")]
    [InlineData("null")]
    public void Missing_or_null_member_is_null(string src) =>
        Assert.Null(Eval(src, Json("""{"order":{"total":1,"nothing":null},"nothing":null}""")));

    [Fact]
    public void Keyword_and_function_names_can_be_member_or_variable_names() => Assert.Equal(
        6m,
        Eval("flags.true + date + now", Json("""{"flags":{"true":1},"date":2,"now":3}""")));

    [Fact]
    public void Non_ascii_identifiers_are_supported() =>
        Assert.Equal(5m, Eval("_şube.tutar2", Json("""{"_şube":{"tutar2":5}}""")));

    [Fact]
    public void Short_circuit_skips_error() => Assert.Equal((object)false, Eval("false && (1 / 0 == 1)"));

    [Theory]
    [InlineData("true || (1 / 0 == 1)", true)]
    [InlineData("false && 1", false)]
    [InlineData("true || 'x'", true)]
    [InlineData("false || false || true || 1", true)]
    [InlineData("true && true && false && 1", false)]
    [InlineData("false || false", false)]
    [InlineData("true && true", true)]
    public void Logical_operators_short_circuit(string src, bool expected) => Assert.Equal((object)expected, Eval(src));

    [Theory]
    [InlineData("null == null", true)]
    [InlineData("null != null", false)]
    [InlineData("1 == null", false)]
    [InlineData("null != 'a'", true)]
    [InlineData("1 == 1.00", true)]
    [InlineData("1 != 2", true)]
    [InlineData("1 == '1'", false)]
    [InlineData("true == 1", false)]
    [InlineData("'a' == 'a'", true)]
    [InlineData("'a' == 'A'", false)]
    [InlineData("false == false", true)]
    [InlineData("date('2026-01-01T03:00:00+03:00') == now()", true)]
    [InlineData("date('2026-01-01') == '2026-01-01'", false)]
    public void Equality_works_across_all_types(string src, bool expected) => Assert.Equal((object)expected, Eval(src));

    [Theory]
    [InlineData("""{"x":1,"y":[1,"a",null,{"z":true}]}""", """{"y":[1.0,"a",null,{"z":true}],"x":1.00}""", true)]
    [InlineData("""{"x":1}""", """{"x":2}""", false)]
    [InlineData("""{"x":1}""", """{"y":1}""", false)]
    [InlineData("""{"x":null}""", "{}", false)]
    [InlineData("[1,2]", "[2,1]", false)]
    [InlineData("[1]", "[1,1]", false)]
    [InlineData("[[1],[]]", "[[1],[]]", true)]
    [InlineData("[]", "{}", false)]
    public void Objects_and_arrays_compare_structurally(string left, string right, bool expected) =>
        Assert.Equal((object)expected, Eval("l == r", Json($$"""{"l":{{left}},"r":{{right}}}""")));

    [Fact]
    public void Object_is_not_equal_to_scalar() =>
        Assert.Equal((object)true, Eval("o != null && o != 1", Json("""{"o":{}}""")));

    [Theory]
    [InlineData("2 > 1", true)]
    [InlineData("2 >= 2", true)]
    [InlineData("2 < 2", false)]
    [InlineData("2 <= 1", false)]
    [InlineData("'B' < 'a'", true)]
    [InlineData("'a' < 'ab'", true)]
    [InlineData("'b' >= 'c'", false)]
    [InlineData("date('2026-01-02') > date('2026-01-01T23:59:59Z')", true)]
    [InlineData("date('2026-01-01') <= now()", true)]
    public void Ordering_numbers_strings_and_dates(string src, bool expected) => Assert.Equal((object)expected, Eval(src));

    [Fact]
    public void Dates_compare() =>
        Assert.Equal((object)true, Eval("date(d) < now()", new() { ["d"] = "2025-12-31T23:00:00Z" }));

    [Theory]
    [InlineData("2026-03-04", "2026-03-04T00:00:00+00:00")]
    [InlineData("2026-03-04T05:06", "2026-03-04T05:06:00+00:00")]
    [InlineData("2026-03-04T05:06:07", "2026-03-04T05:06:07+00:00")]
    [InlineData("2026-03-04T05:06Z", "2026-03-04T05:06:00+00:00")]
    [InlineData("2026-03-04T05:06:07Z", "2026-03-04T05:06:07+00:00")]
    [InlineData("2026-03-04T05:06:07.1234567Z", "2026-03-04T05:06:07.1234567+00:00")]
    [InlineData("2026-03-04T05:06:07.5+03:00", "2026-03-04T05:06:07.5000000+03:00")]
    [InlineData("2026-03-04T05:06:07-05:30", "2026-03-04T05:06:07-05:30")]
    public void Date_parses_iso_8601_and_assumes_utc_without_offset(string input, string expected)
    {
        var result = Assert.IsType<DateTimeOffset>(Eval("date(d)", new() { ["d"] = input }));
        var expectedDate = DateTimeOffset.Parse(expected, CultureInfo.InvariantCulture);

        Assert.Equal(expectedDate, result);
        Assert.Equal(expectedDate.Offset, result.Offset);
    }

    [Theory]
    [InlineData("nope")]
    [InlineData("")]
    [InlineData("01/02/2026")]
    [InlineData("2026-13-01")]
    [InlineData("2026-02-30")]
    [InlineData("2026-1-1")]
    [InlineData("2026-01-01 10:00:00")]
    [InlineData("2026-01-01T10")]
    [InlineData(" 2026-01-01")]
    [InlineData("12:00:00")]
    [InlineData("Thu, 01 Jan 2026 00:00:00 GMT")]
    [InlineData("2026-01-01 ")]
    [InlineData("2026-01-01Z")]
    [InlineData("2026-01-01T10:00 Z")]
    [InlineData("2026-01-01T10:00 +03:00")]
    [InlineData("2026-01-01T10:00:00GMT")]
    [InlineData("2026-01-01T10:00z")]
    [InlineData("2026-01-01t10:00")]
    [InlineData("2026-01-01T10:00+3")]
    [InlineData("2026-01-01T10:00+3:00")]
    [InlineData("2026-01-01T10:00+25:00")]
    [InlineData("2026-01-01T10:00:00.Z")]
    [InlineData("2026-01-01T10:00:00.12345678Z")]
    [InlineData("0001-01-01T00:00:00+01:00")]
    public void Date_rejects_non_iso_8601_text(string input) =>
        Assert.Throws<ExpressionEvaluationException>(() => Eval("date(d)", new() { ["d"] = input }));

    [Fact]
    public void Now_returns_context_time() => Assert.Equal((object)Now, Eval("now()"));

    [Fact]
    public void Single_quoted_strings() => Assert.Equal("a'b", Eval("'a\\'b'"));

    [Theory]
    [InlineData("""  "say \"hi\""  """, "say \"hi\"")]
    [InlineData("""  'back\\slash'  """, "back\\slash")]
    [InlineData("""  "line\nbreak"  """, "line\nbreak")]
    [InlineData("""  "it's"  """, "it's")]
    [InlineData("""  '"quoted"'  """, "\"quoted\"")]
    [InlineData("""  ''  """, "")]
    [InlineData("""  'a && b $ ('  """, "a && b $ (")]
    public void String_literals_and_escapes(string src, string expected) => Assert.Equal(expected, Eval(src));

    [Fact]
    public void String_concatenation() => Assert.Equal("abcd", Eval("'ab' + \"c\" + 'd'"));

    [Theory]
    [InlineData("a + b")]
    [InlineData("a + '' + b")]
    [InlineData("(a + '') + b")]
    public void Concatenation_exactly_at_the_cap_succeeds(string src)
    {
        var prefix = new string('a', ExpressionCompiler.MaxStringLength - 1);

        Assert.Equal(65_536, ExpressionCompiler.MaxStringLength);
        Assert.Equal(prefix + "b", Eval(src, new() { ["a"] = prefix, ["b"] = "b" }));
    }

    [Theory]
    [InlineData("a + b")]
    [InlineData("a + '' + b")]
    [InlineData("a + b + ''")]
    [InlineData("(a + '') + b")]
    [InlineData("a + ('' + b)")]
    public void Concatenation_one_character_past_the_cap_throws(string src)
    {
        var vars = new JsonObject { ["a"] = new string('a', ExpressionCompiler.MaxStringLength - 1), ["b"] = "bb" };

        Assert.Throws<ExpressionEvaluationException>(() => Eval(src, vars));
    }

    [Theory]
    [InlineData("long + ''")]
    [InlineData("'' + long")]
    public void Concatenating_an_already_oversized_string_throws(string src) =>
        Assert.Throws<ExpressionEvaluationException>(
            () => Eval(src, new() { ["long"] = new string('x', ExpressionCompiler.MaxStringLength + 1) }));

    [Fact]
    public void Reading_a_long_variable_without_concatenating_is_not_capped()
    {
        var text = new string('x', ExpressionCompiler.MaxStringLength + 1);

        Assert.Equal(text, Eval("long", new() { ["long"] = text }));
        Assert.Equal((object)true, Eval("long == long", new() { ["long"] = text }));
    }

    [Fact]
    public void Oversized_result_is_rejected_before_it_is_allocated()
    {
        var expression = new ExpressionCompiler().Compile("s + s");
        var context = new EvaluationContext(new() { ["s"] = new string('x', 1_000_000) }, Now);

        // The result would take about 4 MB.
        var allocated = AllocatedBytes(
            () => Assert.Throws<ExpressionEvaluationException>(() => expression.Evaluate(context)));

        Assert.InRange(allocated, 0, 1_000_000);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Longest_chain_of_a_large_variable_fails_fast(bool parsedJson)
    {
        var text = new string('x', 100_000);
        var vars = parsedJson ? Json($$"""{"s":"{{text}}"}""") : new JsonObject { ["s"] = text };
        var expression = new ExpressionCompiler().Compile("s" + string.Concat(Enumerable.Repeat("+s", 2047)));
        var context = new EvaluationContext(vars, Now);

        var stopwatch = Stopwatch.StartNew();
        Assert.Throws<ExpressionEvaluationException>(() => expression.Evaluate(context));

        Assert.InRange(stopwatch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Concatenation_cost_is_linear_in_the_result_length()
    {
        var expression = new ExpressionCompiler().Compile("s" + string.Concat(Enumerable.Repeat("+s", 999)));
        var context = new EvaluationContext(new() { ["s"] = new string('x', 60) }, Now);
        object? result = null;

        var allocated = AllocatedBytes(() => result = expression.Evaluate(context));

        Assert.Equal(new string('x', 60_000), result);
        // The result takes about 120 KB; copying the growing prefix at every '+' would take about 60 MB.
        Assert.InRange(allocated, 0, 1_000_000);
    }

    [Fact]
    public void Whitespace_and_newlines_are_ignored() => Assert.Equal(3m, Eval("\t 1\r\n+\n2 "));

    [Fact]
    public void Results_use_only_the_documented_types()
    {
        var vars = Json("""{"o":{"a":1},"a":[1],"n":1,"s":"2026-01-01","b":true}""");

        Assert.Same(vars["o"], Eval("o", vars));
        Assert.Same(vars["a"], Eval("a", vars));
        Assert.IsType<decimal>(Eval("n", vars));
        Assert.IsType<string>(Eval("s", vars));
        Assert.IsType<bool>(Eval("b", vars));
        Assert.IsType<DateTimeOffset>(Eval("date(s)", vars));
        Assert.Null(Eval("x", vars));
    }

    [Fact]
    public void Json_values_created_in_code_convert_like_parsed_ones()
    {
        var vars = new JsonObject
        {
            ["int"] = 1,
            ["long"] = 5_000_000_000L,
            ["double"] = 0.1,
            ["float"] = 0.2f,
            ["decimal"] = 0.3m,
            ["byte"] = (byte)7,
            ["ulong"] = ulong.MaxValue,
            ["exponent"] = 1e20,
            ["yes"] = true,
            ["text"] = "x",
            ["letter"] = 'y',
            ["moment"] = new DateTimeOffset(2025, 12, 31, 23, 0, 0, TimeSpan.Zero),
            ["wrapped"] = JsonValue.Create(Enumerable.Range(1, 2).ToArray()),
        };

        Assert.Equal(1m, Eval("int", vars));
        Assert.Equal(5_000_000_000m, Eval("long", vars));
        Assert.Equal((object)true, Eval("double + float == decimal", vars));
        Assert.Equal(7m, Eval("byte", vars));
        Assert.Equal((decimal)ulong.MaxValue, Eval("ulong", vars));
        Assert.Equal(100_000_000_000_000_000_000m, Eval("exponent", vars));
        Assert.Equal((object)true, Eval("yes", vars));
        Assert.Equal("x", Eval("text", vars));
        Assert.Equal("y", Eval("letter", vars));
        Assert.Equal((object)true, Eval("date(moment) < now()", vars));
        Assert.IsType<JsonArray>(Eval("wrapped", vars));
    }

    [Fact]
    public void Members_of_a_wrapped_clr_object_are_readable() => Assert.Equal(
        1m,
        Eval("o.a", new() { ["o"] = JsonValue.Create(new Dictionary<string, int> { ["a"] = 1 }) }));

    [Fact]
    public void Parsed_json_numbers_keep_decimal_precision()
    {
        var vars = Json("""{"big":12345678901234567890.123456789,"exp":1.5e3,"a":0.1,"b":0.2}""");

        Assert.Equal(12345678901234567890.123456789m, Eval("big", vars));
        Assert.Equal(1500m, Eval("exp", vars));
        Assert.Equal((object)true, Eval("a + b == 0.3", vars));
    }

    [Fact]
    public void Numbers_do_not_depend_on_current_culture()
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo("tr-TR");
        try
        {
            var vars = Json("""{"parsed":1.25}""");
            vars["created"] = 2.5;

            Assert.Equal(5.25m, Eval("1.5 + parsed + created", vars));
            Assert.Equal((object)true, Eval("'i' > 'I'"));
        }
        finally
        {
            CultureInfo.CurrentCulture = previous;
        }
    }

    [Theory]
    [InlineData("amount > \"abc\"")]
    [InlineData("missing > 1")]
    [InlineData("1 / 0")]
    [InlineData("1 && true")]
    [InlineData("date('nope')")]
    [InlineData("1 % 0")]
    [InlineData("true && 1")]
    [InlineData("false || 'x'")]
    [InlineData("null || true")]
    [InlineData("!1")]
    [InlineData("!missing")]
    [InlineData("-'a'")]
    [InlineData("-missing")]
    [InlineData("'a' + 1")]
    [InlineData("'a' + 'b' + 1")]
    [InlineData("'a' + 'b' + missing")]
    [InlineData("'a' + 'b' - 'c'")]
    [InlineData("1 + 2 + 'a'")]
    [InlineData("1 + 'a'")]
    [InlineData("missing + 1")]
    [InlineData("'a' - 'b'")]
    [InlineData("'a' * 2")]
    [InlineData("true / true")]
    [InlineData("now() + 1")]
    [InlineData("true < false")]
    [InlineData("null <= null")]
    [InlineData("date('2026-01-01') < '2026-01-02'")]
    [InlineData("1 < 2 < 3")]
    [InlineData("date(amount)")]
    [InlineData("date(missing)")]
    [InlineData("date(now())")]
    [InlineData("79228162514264337593543950335 + 1")]
    [InlineData("-79228162514264337593543950335 - 1")]
    [InlineData("79228162514264337593543950335 * 2")]
    [InlineData("79228162514264337593543950335 / 0.1")]
    public void Runtime_errors_throw_evaluation_exception(string src) =>
        Assert.Throws<ExpressionEvaluationException>(() => Eval(src, new() { ["amount"] = 5 }));

    [Fact]
    public void Json_number_outside_decimal_range_throws_evaluation_exception() =>
        Assert.Throws<ExpressionEvaluationException>(() => Eval("x", Json("""{"x":1e400}""")));

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(1e300)]
    public void Unrepresentable_double_throws_evaluation_exception(double value) =>
        Assert.Throws<ExpressionEvaluationException>(() => Eval("x", new() { ["x"] = value }));

    [Theory]
    [InlineData("1 +")]
    [InlineData("(1")]
    [InlineData("foo(1)")]
    [InlineData("\"unterminated")]
    [InlineData("a $ b")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1 2")]
    [InlineData("1)")]
    [InlineData("()")]
    [InlineData("a = 1")]
    [InlineData("a & b")]
    [InlineData("a | b")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("a.")]
    [InlineData("a.1")]
    [InlineData("a..b")]
    [InlineData("(a).b")]
    [InlineData("a.b()")]
    [InlineData("true()")]
    [InlineData("now(1)")]
    [InlineData("now(")]
    [InlineData("date()")]
    [InlineData("date('a', 'b')")]
    [InlineData("date('a'")]
    [InlineData("Date('2026-01-01')")]
    [InlineData("'bad \\t escape'")]
    [InlineData("'trailing \\")]
    [InlineData("* 1")]
    [InlineData("+1")]
    [InlineData("79228162514264337593543950336")]
    public void Syntax_errors_throw_at_compile(string src) =>
        Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(src));

    [Theory]
    [InlineData("a $ b", 2)]
    [InlineData("1 +", 3)]
    [InlineData("1 2", 2)]
    [InlineData("1 + foo(1)", 4)]
    [InlineData("x == \"abc", 5)]
    [InlineData("'ab\\q'", 3)]
    public void Syntax_error_reports_zero_based_position(string src, int position)
    {
        var error = Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(src));

        Assert.Equal(position, error.Position);
    }

    [Fact]
    public void Deep_nesting_rejected() =>
        Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(new string('(', 65) + "1" + new string(')', 65)));

    [Fact]
    public void Nesting_at_limit_accepted() =>
        Assert.Equal(1m, Eval(new string('(', 64) + "1" + new string(')', 64)));

    [Theory]
    [InlineData("!", "true", "")]
    [InlineData("-", "1", "")]
    [InlineData("date(", "'2026-01-01'", ")")]
    public void Unary_operators_and_function_arguments_count_as_nesting(string open, string core, string close)
    {
        string Nested(int levels) =>
            string.Concat(Enumerable.Repeat(open, levels)) + core + string.Concat(Enumerable.Repeat(close, levels));
        var compiler = new ExpressionCompiler();

        Assert.NotNull(compiler.Compile(Nested(64)));
        Assert.Throws<ExpressionSyntaxException>(() => compiler.Compile(Nested(65)));
    }

    [Fact]
    public void Mixed_nesting_is_counted_cumulatively()
    {
        var source = new string('!', 32) + new string('(', 33) + "true" + new string(')', 33);

        Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(source));
    }

    [Fact]
    public void Sibling_groups_do_not_accumulate_nesting() =>
        Assert.Equal(100m, Eval(string.Join("+", Enumerable.Repeat("(-(-1))", 100))));

    [Fact]
    public void Long_expression_rejected() =>
        Assert.Throws<ExpressionSyntaxException>(() => new ExpressionCompiler().Compile(string.Join(" + ", Enumerable.Repeat("1", 2100))));

    [Fact]
    public void Source_length_limit_is_4096_characters()
    {
        var compiler = new ExpressionCompiler();
        var atLimit = "1".PadRight(4096);

        Assert.Equal(atLimit, compiler.Compile(atLimit).Source);
        Assert.Throws<ExpressionSyntaxException>(() => compiler.Compile(atLimit + " "));
    }

    [Theory]
    [InlineData("1", "+1", 2047)]
    [InlineData("a", ".a", 2047)]
    [InlineData("true", "&&true", 680)]
    [InlineData("false", "||false", 580)]
    [InlineData("1", "==1", 1300)]
    public void Long_operator_chains_run_on_a_small_stack(string first, string link, int count)
    {
        var source = first + string.Concat(Enumerable.Repeat(link, count));

        RunOnSmallStack(() =>
        {
            var expression = new ExpressionCompiler().Compile(source);
            try
            {
                expression.Evaluate(new([], Now));
            }
            catch (ExpressionEvaluationException)
            {
                // "1==1==1" is a type-valid but meaningless chain; only stack safety matters here.
            }
        });
    }

    [Fact]
    public void Worst_case_nesting_compiles_and_runs_on_half_the_default_stack()
    {
        RunOnSmallStack(
            () =>
            {
                var expression = new ExpressionCompiler().Compile(WorstCaseNesting);
                Assert.Throws<ExpressionEvaluationException>(() => expression.Evaluate(new([], Now)));
            },
            HalfDefaultStack);
    }

    [Fact]
    public void Worst_case_nesting_on_a_smaller_stack_is_refused_not_a_crash()
    {
        // Whether it fits depends on the platform and the JIT tier; either way the process must live.
        RunOnSmallStack(() =>
        {
            try
            {
                var expression = new ExpressionCompiler().Compile(WorstCaseNesting);
                Assert.Throws<ExpressionEvaluationException>(() => expression.Evaluate(new([], Now)));
            }
            catch (ExpressionSyntaxException ex)
            {
                Assert.Contains("too deeply for the stack", ex.Message, StringComparison.Ordinal);
            }
        });
    }

    [Fact]
    public void Compiled_expression_is_reusable_across_threads()
    {
        var expression = new ExpressionCompiler().Compile("a * 2 + 1");

        Parallel.For(0, 1000, i =>
            Assert.Equal((object)(i * 2m + 1), expression.Evaluate(new(new() { ["a"] = i }, Now))));
    }

    private static long AllocatedBytes(Action action)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }

    // Every precedence level is open at each of the 64 nesting levels.
    private static readonly string WorstCaseNesting =
        string.Concat(Enumerable.Repeat("false||true&&0!=0<1+1*(", 64)) + "1" + new string(')', 64);

    // Half of 1 MB, the smallest default thread stack the engine runs on (Windows, IIS in-process).
    private const int HalfDefaultStack = 512 * 1024;

    private const int SmallStack = 256 * 1024;

    private static void RunOnSmallStack(Action action, int maxStackSize = SmallStack)
    {
        Exception? failure = null;
        var thread = new Thread(
            () =>
            {
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            },
            maxStackSize);

        thread.Start();
        thread.Join();

        Assert.Null(failure);
    }
}
