using System;
using System.Collections;
using System.Collections.Generic;
using System.Data.Common;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using BoltMySql.Mapping;

namespace BoltMySql.Sql
{
    internal readonly struct SqlParam
    {
        public string Name { get; }
        public object? Value { get; }

        public SqlParam(string name, object? value)
        {
            Name = name;
            Value = value;
        }
    }

    internal readonly struct SqlFragment
    {
        public string Sql { get; }
        public IReadOnlyList<SqlParam> Parameters { get; }

        public SqlFragment(string sql, IReadOnlyList<SqlParam> parameters)
        {
            Sql = sql;
            Parameters = parameters;
        }
    }

    internal sealed class WhereTranslator
    {
        private readonly IReadOnlyList<EntityMap> _maps;
        private readonly IReadOnlyList<ParameterExpression> _params;
        private readonly bool _qualify;
        private readonly List<SqlParam> _parameters;
        private readonly StringBuilder _sql = new StringBuilder();
        private int _nextParamIndex;

        // maps: entity map for each lambda parameter, by position. qualify: prefix columns with their table (joins).
        private WhereTranslator(LambdaExpression lambda, IReadOnlyList<EntityMap> maps, bool qualify, List<SqlParam> parameters, int startParamIndex)
        {
            if (lambda.Parameters.Count > maps.Count)
                throw new ArgumentException("Lambda has more parameters than entity maps.", nameof(lambda));

            _maps = maps;
            _params = lambda.Parameters;
            _qualify = qualify;
            _parameters = parameters;
            _nextParamIndex = startParamIndex;
        }

        public static SqlFragment Translate<T>(Expression<Func<T, bool>> predicate, int startParamIndex = 0)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            var parameters = new List<SqlParam>();
            var sql = TranslateInto(predicate, new[] { EntityMap.For<T>() }, false, parameters, ref startParamIndex);
            return new SqlFragment(sql, parameters);
        }

        public static string TranslateInto<T>(
            Expression<Func<T, bool>> predicate,
            List<SqlParam> parameters,
            ref int nextParamIndex) =>
            TranslateInto(predicate, new[] { EntityMap.For<T>() }, false, parameters, ref nextParamIndex);

        public static string TranslateInto(
            LambdaExpression predicate,
            IReadOnlyList<EntityMap> maps,
            bool qualify,
            List<SqlParam> parameters,
            ref int nextParamIndex)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            var translator = new WhereTranslator(predicate, maps, qualify, parameters, nextParamIndex);
            translator.VisitBoolean(predicate.Body);
            nextParamIndex = translator._nextParamIndex;
            return translator._sql.ToString();
        }

        /// <summary>SQL for a column selector such as <c>x =&gt; x.Name</c> or <c>(a, b) =&gt; b.CreatedAt.Year</c>.</summary>
        public static string ColumnSql(LambdaExpression selector, IReadOnlyList<EntityMap> maps, bool qualify)
        {
            if (selector == null)
                throw new ArgumentNullException(nameof(selector));

            var translator = new WhereTranslator(selector, maps, qualify, new List<SqlParam>(), 0);
            if (translator.TryExtractEntityColumn(selector.Body, out _, out var sql))
                return sql;

            throw new NotSupportedException(
                $"Expression '{selector}' is not a simple column selector. Only direct property access like 'x => x.Property' (or x.Date.Year/Month/Day) is supported.");
        }

        /// <summary>
        /// Builds the SELECT list and a row materializer for a projection such as <c>x =&gt; new { x.Id, x.Name }</c>.
        /// Every entity column referenced becomes one SELECT column; the rest of the projection (string concatenation, etc.)
        /// runs on the values read back, so it never filters rows client-side.
        /// </summary>
        public static (string SelectSql, Func<DbDataReader, TResult> Map) BuildProjection<TResult>(
            LambdaExpression selector, IReadOnlyList<EntityMap> maps, bool qualify)
        {
            if (selector == null)
                throw new ArgumentNullException(nameof(selector));

            // Compiling the materializer costs ~1 ms, so reuse it for the same projection shape.
            // Projections that capture variables are not cached: their text is identical while the captured value changes.
            var key = HasCapturedValues(selector) ? null : ProjectionKey(typeof(TResult), selector, maps, qualify);
            if (key != null && ProjectionCache.TryGetValue(key, out var cached))
                return ((string, Func<DbDataReader, TResult>))cached;

            var built = CompileProjection<TResult>(selector, maps, qualify);
            if (key != null)
                ProjectionCache.TryAdd(key, built);
            return built;
        }

        // shortcut: unbounded, keyed by projection text; fine because shapes come from source code, not user input
        private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, object> ProjectionCache =
            new System.Collections.Concurrent.ConcurrentDictionary<string, object>(StringComparer.Ordinal);

        private static string ProjectionKey(Type result, LambdaExpression selector, IReadOnlyList<EntityMap> maps, bool qualify)
        {
            var sb = new StringBuilder(result.AssemblyQualifiedName).Append('|').Append(qualify ? 'Q' : 'U');
            foreach (var map in maps)
                sb.Append('|').Append(map.EntityType.AssemblyQualifiedName);
            return sb.Append('|').Append(selector).ToString();
        }

        /// <summary>True when the lambda reads a captured variable (closure object), whose value can differ per call.</summary>
        private static bool HasCapturedValues(LambdaExpression selector)
        {
            var finder = new CapturedValueFinder();
            finder.Visit(selector.Body);
            return finder.Found;
        }

        private sealed class CapturedValueFinder : ExpressionVisitor
        {
            public bool Found { get; private set; }

            protected override Expression VisitConstant(ConstantExpression node)
            {
                var v = node.Value;
                if (v != null && !(v is string) && !v.GetType().IsPrimitive && !v.GetType().IsEnum && !(v is decimal))
                    Found = true;
                return node;
            }
        }

        private static (string SelectSql, Func<DbDataReader, TResult> Map) CompileProjection<TResult>(
            LambdaExpression selector, IReadOnlyList<EntityMap> maps, bool qualify)
        {
            var translator = new WhereTranslator(selector, maps, qualify, new List<SqlParam>(), 0);
            var rewriter = new ProjectionRewriter(translator);
            var body = rewriter.Visit(selector.Body);

            if (rewriter.Columns.Count == 0)
                throw new NotSupportedException($"Projection '{selector}' reads no columns.");

            if (body.Type != typeof(TResult))
                body = Expression.Convert(body, typeof(TResult));

            var map = Expression.Lambda<Func<DbDataReader, TResult>>(body, rewriter.Reader).Compile();
            return (string.Join(", ", rewriter.Columns), map);
        }

        public static ColumnMap ExtractColumn<T>(LambdaExpression selector)
        {
            if (selector == null)
                throw new ArgumentNullException(nameof(selector));

            var map = EntityMap.For<T>();
            var param = selector.Parameters[0];
            var body = UnwrapConvert(selector.Body);

            if (body is MemberExpression member && member.Expression == param && member.Member is PropertyInfo prop)
            {
                if (map.ByPropertyName.TryGetValue(prop.Name, out var col))
                    return col;

                throw new NotSupportedException(
                    $"Property '{typeof(T).Name}.{prop.Name}' is not mapped to a database column (check [Ignore] or property accessibility).");
            }

            throw new NotSupportedException(
                $"Expression '{selector}' is not a simple column selector. Only direct property access like 'x => x.Property' is supported.");
        }

        private string AddParam(object? value)
        {
            var name = SqlDialect.ParamName(_nextParamIndex++);
            _parameters.Add(new SqlParam(name, TypeMap.ToDbValue(value)));
            return name;
        }

        private void VisitBoolean(Expression expr)
        {
            switch (expr)
            {
                case BinaryExpression bin when bin.NodeType == ExpressionType.AndAlso:
                    _sql.Append('(');
                    VisitBoolean(bin.Left);
                    _sql.Append(" AND ");
                    VisitBoolean(bin.Right);
                    _sql.Append(')');
                    return;

                case BinaryExpression bin when bin.NodeType == ExpressionType.OrElse:
                    _sql.Append('(');
                    VisitBoolean(bin.Left);
                    _sql.Append(" OR ");
                    VisitBoolean(bin.Right);
                    _sql.Append(')');
                    return;

                case BinaryExpression bin when IsComparison(bin.NodeType):
                    VisitComparison(bin);
                    return;

                case UnaryExpression unary when unary.NodeType == ExpressionType.Not:
                    VisitNot(unary.Operand);
                    return;

                case MethodCallExpression call:
                    VisitMethodCall(call);
                    return;

                case MemberExpression member:
                    VisitBooleanMember(member, negated: false);
                    return;

                case ConstantExpression constant when constant.Value is bool b:
                    _sql.Append(b ? "1 = 1" : "1 = 0");
                    return;

                default:
                    if (expr.Type == typeof(bool) && !ContainsParameter(expr))
                    {
                        var val = (bool)EvaluateValue(expr)!;
                        _sql.Append(val ? "1 = 1" : "1 = 0");
                        return;
                    }

                    throw Unsupported(expr);
            }
        }

        private void VisitNot(Expression operand)
        {
            if (operand is MemberExpression member)
            {
                VisitBooleanMember(member, negated: true);
                return;
            }

            _sql.Append("NOT (");
            VisitBoolean(operand);
            _sql.Append(')');
        }

        private void VisitBooleanMember(MemberExpression member, bool negated)
        {
            // Nullable<T>.HasValue on entity column
            if (member.Member.Name == "HasValue" &&
                member.Expression != null &&
                Nullable.GetUnderlyingType(member.Expression.Type) != null &&
                TryExtractEntityColumn(member.Expression, out _, out var nullableSql))
            {
                _sql.Append(nullableSql);
                _sql.Append(negated ? " IS NULL" : " IS NOT NULL");
                return;
            }

            // Direct bool entity column: x.IsActive / !x.IsActive
            if (TryExtractEntityColumn(member, out var col, out var colSql) && col.UnderlyingType == typeof(bool))
            {
                _sql.Append(colSql);
                _sql.Append(negated ? " = 0" : " = 1");
                return;
            }

            // Captured boolean variable/property (does not reference entity parameter)
            if (member.Type == typeof(bool) && !ContainsParameter(member))
            {
                var val = (bool)EvaluateValue(member)!;
                if (negated) val = !val;
                _sql.Append(val ? "1 = 1" : "1 = 0");
                return;
            }

            throw Unsupported(member);
        }

        private void VisitComparison(BinaryExpression bin)
        {
            var leftIsCol = TryExtractEntityColumn(bin.Left, out var leftCol, out var leftSql);
            var rightIsCol = TryExtractEntityColumn(bin.Right, out var rightCol, out var rightSql);

            if (leftIsCol && rightIsCol)
            {
                _sql.Append(leftSql)
                    .Append(' ')
                    .Append(ComparisonOperator(bin.NodeType))
                    .Append(' ')
                    .Append(rightSql);
                return;
            }

            ColumnMap col;
            string colSql;
            Expression valueExpr;
            ExpressionType op;

            if (leftIsCol && !ContainsParameter(bin.Right))
            {
                col = leftCol;
                colSql = leftSql;
                valueExpr = bin.Right;
                op = bin.NodeType;
            }
            else if (rightIsCol && !ContainsParameter(bin.Left))
            {
                col = rightCol;
                colSql = rightSql;
                valueExpr = bin.Left;
                op = FlipComparison(bin.NodeType);
            }
            else
            {
                throw Unsupported(bin);
            }

            var value = EvaluateValue(valueExpr);
            if (value == null)
            {
                if (op == ExpressionType.Equal)
                {
                    _sql.Append(colSql).Append(" IS NULL");
                    return;
                }
                if (op == ExpressionType.NotEqual)
                {
                    _sql.Append(colSql).Append(" IS NOT NULL");
                    return;
                }

                throw new NotSupportedException(
                    $"Comparison operator '{op}' with null is not supported in BoltMySql. Use == null or != null.");
            }

            var pName = AddParam(value);

            // C# `x.Col != v` is true for null rows; SQL `<>` is not, so include them explicitly.
            if (op == ExpressionType.NotEqual && col.IsNullable)
            {
                _sql.Append('(').Append(colSql).Append(" <> ").Append(pName)
                    .Append(" OR ").Append(colSql).Append(" IS NULL)");
                return;
            }

            _sql.Append(colSql)
                .Append(' ')
                .Append(ComparisonOperator(op))
                .Append(' ')
                .Append(pName);
        }

        private void VisitMethodCall(MethodCallExpression call)
        {
            // String matching: x.Name.StartsWith(term), EndsWith(term), Contains(term)
            if (call.Method.DeclaringType == typeof(string) &&
                call.Object != null &&
                call.Arguments.Count == 1 &&
                call.Arguments[0].Type == typeof(string) &&
                (call.Method.Name == nameof(string.StartsWith) ||
                 call.Method.Name == nameof(string.EndsWith) ||
                 call.Method.Name == nameof(string.Contains)))
            {
                if (!TryExtractEntityColumn(call.Object, out _, out var colSql) || ContainsParameter(call.Arguments[0]))
                    throw Unsupported(call);

                var raw = (string?)EvaluateValue(call.Arguments[0]);
                if (raw == null)
                {
                    _sql.Append("1 = 0");
                    return;
                }

                var escaped = SqlDialect.EscapeLike(raw);
                var pattern = call.Method.Name switch
                {
                    nameof(string.StartsWith) => escaped + "%",
                    nameof(string.EndsWith) => "%" + escaped,
                    _ => "%" + escaped + "%"
                };

                var pName = AddParam(pattern);
                _sql.Append(colSql)
                    .Append(" LIKE ")
                    .Append(pName)
                    .Append(" ESCAPE '")
                    .Append(SqlDialect.LikeEscapeChar)
                    .Append('\'');
                return;
            }

            // Collection IN: Enumerable.Contains(source, x.Id) or MemoryExtensions.Contains(span, x.Id)
            if (call.Method.Name == "Contains" && call.Object == null && call.Arguments.Count == 2)
            {
                var declType = call.Method.DeclaringType;
                if (declType == typeof(Enumerable) || declType == typeof(MemoryExtensions))
                {
                    var sourceExpr = UnwrapSpanConversion(call.Arguments[0]);
                    var itemExpr = call.Arguments[1];
                    EmitInClause(sourceExpr, itemExpr, call);
                    return;
                }
            }

            // Collection IN: list.Contains(x.Id)
            if (call.Method.Name == "Contains" &&
                call.Object != null &&
                call.Object.Type != typeof(string) &&
                typeof(IEnumerable).IsAssignableFrom(call.Object.Type) &&
                call.Arguments.Count == 1)
            {
                EmitInClause(call.Object, call.Arguments[0], call);
                return;
            }

            throw Unsupported(call);
        }

        private void EmitInClause(Expression sourceExpr, Expression itemExpr, Expression originalExpr)
        {
            if (!TryExtractEntityColumn(itemExpr, out _, out var colSql) || ContainsParameter(sourceExpr))
                throw Unsupported(originalExpr);

            var rawSource = EvaluateValue(sourceExpr);
            if (rawSource == null || !(rawSource is IEnumerable enumerable))
            {
                _sql.Append("1 = 0");
                return;
            }

            var nonNullValues = new List<object>();
            var hasNull = false;

            foreach (var item in enumerable)
            {
                if (item == null)
                    hasNull = true;
                else
                    nonNullValues.Add(item);
            }

            if (nonNullValues.Count == 0 && !hasNull)
            {
                _sql.Append("1 = 0");
                return;
            }

            if (nonNullValues.Count == 0 && hasNull)
            {
                _sql.Append(colSql).Append(" IS NULL");
                return;
            }

            if (hasNull)
                _sql.Append('(');

            _sql.Append(colSql).Append(" IN (");
            for (var i = 0; i < nonNullValues.Count; i++)
            {
                if (i > 0)
                    _sql.Append(", ");
                _sql.Append(AddParam(nonNullValues[i]));
            }
            _sql.Append(')');

            if (hasNull)
                _sql.Append(" OR ").Append(colSql).Append(" IS NULL)");
        }

        /// <summary>
        /// Recognizes an entity column (optionally via <c>.Value</c> or a <c>.Year/.Month/.Day</c> date part).
        /// <paramref name="sql"/> is the quoted (and, for joins, table-qualified) SQL for it.
        /// </summary>
        private bool TryExtractEntityColumn(Expression expr, out ColumnMap column, out string sql)
        {
            var unwrapped = UnwrapConvert(expr);

            // Date parts: x.Created.Year / .Month / .Day -> YEAR(col) / MONTH(col) / DAY(col)
            if (unwrapped is MemberExpression part &&
                part.Expression != null &&
                IsDateType(TypeMap.UnwrapNullable(part.Expression.Type)) &&
                DatePartFunctions.TryGetValue(part.Member.Name, out var func) &&
                TryExtractEntityColumn(part.Expression, out column, out var inner))
            {
                sql = func + "(" + inner + ")";
                return true;
            }

            // Handle x.NullableProp.Value
            if (unwrapped is MemberExpression valueMember &&
                valueMember.Member.Name == "Value" &&
                valueMember.Expression != null &&
                Nullable.GetUnderlyingType(valueMember.Expression.Type) != null)
            {
                unwrapped = UnwrapConvert(valueMember.Expression);
            }

            if (unwrapped is MemberExpression member &&
                member.Expression is ParameterExpression p &&
                member.Member is PropertyInfo prop)
            {
                var index = IndexOfParam(p);
                if (index >= 0)
                {
                    var map = _maps[index];
                    if (!map.ByPropertyName.TryGetValue(prop.Name, out column!))
                        throw new NotSupportedException(
                            $"Property '{map.EntityType.Name}.{prop.Name}' is not mapped to a database column (check [Ignore]).");

                    sql = _qualify ? map.QuotedTable + "." + column.QuotedColumn : column.QuotedColumn;
                    return true;
                }
            }

            column = null!;
            sql = null!;
            return false;
        }

        private static readonly Dictionary<string, string> DatePartFunctions = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["Year"] = "YEAR",
            ["Month"] = "MONTH",
            ["Day"] = "DAY"
        };

        private static bool IsDateType(Type t)
        {
#if NET8_0_OR_GREATER
            if (t == typeof(DateOnly))
                return true;
#endif
            return t == typeof(DateTime) || t == typeof(DateTimeOffset);
        }

        private int IndexOfParam(ParameterExpression p)
        {
            for (var i = 0; i < _params.Count; i++)
            {
                if (_params[i] == p)
                    return i;
            }
            return -1;
        }

        private bool ContainsParameter(Expression expr)
        {
            var finder = new ParameterFinder(_params);
            finder.Visit(expr);
            return finder.Found;
        }

        private sealed class ProjectionRewriter : ExpressionVisitor
        {
            private static readonly MethodInfo ReadScalarMethod =
                typeof(DataReaderHelpers).GetMethod(nameof(DataReaderHelpers.ReadScalar))!;

            private readonly WhereTranslator _translator;
            private readonly Dictionary<string, int> _ordinals = new Dictionary<string, int>(StringComparer.Ordinal);

            public ProjectionRewriter(WhereTranslator translator) => _translator = translator;

            public ParameterExpression Reader { get; } = Expression.Parameter(typeof(DbDataReader), "reader");
            public List<string> Columns { get; } = new List<string>();

            protected override Expression VisitMember(MemberExpression node)
            {
                if (!_translator.TryExtractEntityColumn(node, out _, out var sql))
                    return base.VisitMember(node);

                if (!_ordinals.TryGetValue(sql, out var ordinal))
                {
                    ordinal = Columns.Count;
                    Columns.Add(sql);
                    _ordinals[sql] = ordinal;
                }

                return Expression.Call(ReadScalarMethod.MakeGenericMethod(node.Type), Reader, Expression.Constant(ordinal));
            }

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (_translator.IndexOfParam(node) >= 0)
                    throw new NotSupportedException(
                        "Select must read individual columns, e.g. x => new { x.Id, x.Name }. Selecting the whole entity is what ToListAsync() does.");
                return base.VisitParameter(node);
            }
        }

        private static Expression UnwrapConvert(Expression expr)
        {
            while (expr is UnaryExpression u &&
                   (u.NodeType == ExpressionType.Convert || u.NodeType == ExpressionType.ConvertChecked))
            {
                expr = u.Operand;
            }
            return expr;
        }

        private static Expression UnwrapSpanConversion(Expression expr)
        {
            while (true)
            {
                if (expr is UnaryExpression u &&
                    (u.NodeType == ExpressionType.Convert || u.NodeType == ExpressionType.ConvertChecked))
                {
                    expr = u.Operand;
                    continue;
                }

                if (expr is MethodCallExpression m &&
                    m.Method.Name == "op_Implicit" &&
                    m.Arguments.Count == 1)
                {
                    expr = m.Arguments[0];
                    continue;
                }

                return expr;
            }
        }

        private static object? EvaluateValue(Expression expr)
        {
            // Fast path: constant or simple closure field/property chain (avoids Expression.Compile overhead)
            if (TryEvaluateSimple(expr, out var simpleValue))
                return simpleValue;

            var boxed = Expression.Convert(expr, typeof(object));
            return Expression.Lambda<Func<object?>>(boxed).Compile()();
        }

        private static bool TryEvaluateSimple(Expression expr, out object? value)
        {
            switch (expr)
            {
                case ConstantExpression c:
                    value = c.Value;
                    return true;

                case UnaryExpression u when u.NodeType == ExpressionType.Convert || u.NodeType == ExpressionType.ConvertChecked:
                    if (TryEvaluateSimple(u.Operand, out var inner))
                    {
                        if (inner == null)
                        {
                            value = null;
                            return true;
                        }
                        var target = TypeMap.UnwrapNullable(u.Type);
                        if (target.IsInstanceOfType(inner))
                        {
                            value = inner;
                            return true;
                        }
                        if (target.IsEnum)
                        {
                            value = Enum.ToObject(target, inner);
                            return true;
                        }
                        if (inner.GetType().IsEnum && (target == typeof(int) || target == typeof(long) || target == typeof(short) || target == typeof(byte)))
                        {
                            value = Convert.ChangeType(inner, target);
                            return true;
                        }
                    }
                    break;

                case MemberExpression m:
                    object? instance = null;
                    if (m.Expression != null)
                    {
                        if (!TryEvaluateSimple(m.Expression, out instance))
                        {
                            value = null;
                            return false;
                        }
                        if (instance == null)
                            throw new NullReferenceException($"Captured member '{m.Member.Name}' evaluated on a null reference.");
                    }

                    if (m.Member is FieldInfo fi)
                    {
                        value = fi.GetValue(instance);
                        return true;
                    }
                    if (m.Member is PropertyInfo pi)
                    {
                        value = pi.GetValue(instance);
                        return true;
                    }
                    break;
            }

            value = null;
            return false;
        }

        private static bool IsComparison(ExpressionType nodeType) => nodeType switch
        {
            ExpressionType.Equal => true,
            ExpressionType.NotEqual => true,
            ExpressionType.LessThan => true,
            ExpressionType.LessThanOrEqual => true,
            ExpressionType.GreaterThan => true,
            ExpressionType.GreaterThanOrEqual => true,
            _ => false
        };

        private static string ComparisonOperator(ExpressionType nodeType) => nodeType switch
        {
            ExpressionType.Equal => "=",
            ExpressionType.NotEqual => "<>",
            ExpressionType.LessThan => "<",
            ExpressionType.LessThanOrEqual => "<=",
            ExpressionType.GreaterThan => ">",
            ExpressionType.GreaterThanOrEqual => ">=",
            _ => throw new NotSupportedException($"Unsupported comparison operator '{nodeType}'.")
        };

        private static ExpressionType FlipComparison(ExpressionType nodeType) => nodeType switch
        {
            ExpressionType.LessThan => ExpressionType.GreaterThan,
            ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
            ExpressionType.GreaterThan => ExpressionType.LessThan,
            ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
            _ => nodeType
        };

        private static NotSupportedException Unsupported(Expression expr) =>
            new NotSupportedException(
                $"Expression '{expr}' (node type: {expr.NodeType}) is not supported by BoltMySql. " +
                "For complex SQL expressions, use RawQueryAsync or RawExecuteAsync with parameters.");

        private sealed class ParameterFinder : ExpressionVisitor
        {
            private readonly IReadOnlyList<ParameterExpression> _targets;
            public bool Found { get; private set; }

            public ParameterFinder(IReadOnlyList<ParameterExpression> targets) => _targets = targets;

            protected override Expression VisitParameter(ParameterExpression node)
            {
                for (var i = 0; i < _targets.Count; i++)
                {
                    if (node == _targets[i])
                        Found = true;
                }
                return base.VisitParameter(node);
            }
        }
    }
}
