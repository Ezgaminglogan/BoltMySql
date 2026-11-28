using System;
using System.Collections;
using System.Collections.Generic;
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
        private readonly EntityMap _map;
        private readonly ParameterExpression _param;
        private readonly List<SqlParam> _parameters;
        private readonly StringBuilder _sql = new StringBuilder();
        private int _nextParamIndex;

        private WhereTranslator(EntityMap map, ParameterExpression param, List<SqlParam> parameters, int startParamIndex)
        {
            _map = map;
            _param = param;
            _parameters = parameters;
            _nextParamIndex = startParamIndex;
        }

        public static SqlFragment Translate<T>(Expression<Func<T, bool>> predicate, int startParamIndex = 0)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            var parameters = new List<SqlParam>();
            var translator = new WhereTranslator(EntityMap.For<T>(), predicate.Parameters[0], parameters, startParamIndex);
            translator.VisitBoolean(predicate.Body);
            return new SqlFragment(translator._sql.ToString(), parameters);
        }

        public static string TranslateInto<T>(
            Expression<Func<T, bool>> predicate,
            List<SqlParam> parameters,
            ref int nextParamIndex)
        {
            if (predicate == null)
                throw new ArgumentNullException(nameof(predicate));

            var translator = new WhereTranslator(EntityMap.For<T>(), predicate.Parameters[0], parameters, nextParamIndex);
            translator.VisitBoolean(predicate.Body);
            nextParamIndex = translator._nextParamIndex;
            return translator._sql.ToString();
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
                TryExtractEntityColumn(member.Expression, out var nullableCol))
            {
                _sql.Append(nullableCol.QuotedColumn);
                _sql.Append(negated ? " IS NULL" : " IS NOT NULL");
                return;
            }

            // Direct bool entity column: x.IsActive / !x.IsActive
            if (TryExtractEntityColumn(member, out var col) && col.UnderlyingType == typeof(bool))
            {
                _sql.Append(col.QuotedColumn);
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
            var leftIsCol = TryExtractEntityColumn(bin.Left, out var leftCol);
            var rightIsCol = TryExtractEntityColumn(bin.Right, out var rightCol);

            if (leftIsCol && rightIsCol)
            {
                _sql.Append(leftCol.QuotedColumn)
                    .Append(' ')
                    .Append(ComparisonOperator(bin.NodeType))
                    .Append(' ')
                    .Append(rightCol.QuotedColumn);
                return;
            }

            ColumnMap col;
            Expression valueExpr;
            ExpressionType op;

            if (leftIsCol && !ContainsParameter(bin.Right))
            {
                col = leftCol;
                valueExpr = bin.Right;
                op = bin.NodeType;
            }
            else if (rightIsCol && !ContainsParameter(bin.Left))
            {
                col = rightCol;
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
                    _sql.Append(col.QuotedColumn).Append(" IS NULL");
                    return;
                }
                if (op == ExpressionType.NotEqual)
                {
                    _sql.Append(col.QuotedColumn).Append(" IS NOT NULL");
                    return;
                }

                throw new NotSupportedException(
                    $"Comparison operator '{op}' with null is not supported in BoltMySql. Use == null or != null.");
            }

            var pName = AddParam(value);
            _sql.Append(col.QuotedColumn)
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
                if (!TryExtractEntityColumn(call.Object, out var col) || ContainsParameter(call.Arguments[0]))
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
                _sql.Append(col.QuotedColumn)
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
            if (!TryExtractEntityColumn(itemExpr, out var col) || ContainsParameter(sourceExpr))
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
                _sql.Append(col.QuotedColumn).Append(" IS NULL");
                return;
            }

            if (hasNull)
                _sql.Append('(');

            _sql.Append(col.QuotedColumn).Append(" IN (");
            for (var i = 0; i < nonNullValues.Count; i++)
            {
                if (i > 0)
                    _sql.Append(", ");
                _sql.Append(AddParam(nonNullValues[i]));
            }
            _sql.Append(')');

            if (hasNull)
                _sql.Append(" OR ").Append(col.QuotedColumn).Append(" IS NULL)");
        }

        private bool TryExtractEntityColumn(Expression expr, out ColumnMap column)
        {
            var unwrapped = UnwrapConvert(expr);

            // Handle x.NullableProp.Value
            if (unwrapped is MemberExpression valueMember &&
                valueMember.Member.Name == "Value" &&
                valueMember.Expression != null &&
                Nullable.GetUnderlyingType(valueMember.Expression.Type) != null)
            {
                unwrapped = UnwrapConvert(valueMember.Expression);
            }

            if (unwrapped is MemberExpression member &&
                member.Expression == _param &&
                member.Member is PropertyInfo prop)
            {
                if (_map.ByPropertyName.TryGetValue(prop.Name, out column!))
                    return true;

                throw new NotSupportedException(
                    $"Property '{_map.EntityType.Name}.{prop.Name}' is not mapped to a database column (check [Ignore]).");
            }

            column = null!;
            return false;
        }

        private bool ContainsParameter(Expression expr)
        {
            var finder = new ParameterFinder(_param);
            finder.Visit(expr);
            return finder.Found;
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
            private readonly ParameterExpression _target;
            public bool Found { get; private set; }

            public ParameterFinder(ParameterExpression target) => _target = target;

            protected override Expression VisitParameter(ParameterExpression node)
            {
                if (node == _target)
                    Found = true;
                return base.VisitParameter(node);
            }
        }
    }
}
