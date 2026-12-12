using System.Linq;
using System.Text;
using SharpPortico.Generator.Model;

namespace SharpPortico.Generator.Emit;

/// <summary>
/// Emits hand-written Google.Protobuf.IMessage implementations for every
/// message in the model. No reflection; NativeAOT-safe.
/// </summary>
internal static class MessageEmitter
{
    public static void EmitAll(CodeWriter w, GrpcModel model)
    {
        foreach (var enumModel in model.Enums)
        {
            EmitEnum(w, enumModel);
            w.Line();
        }

        foreach (var msg in model.Messages)
        {
            EmitMessage(w, msg);
            w.Line();
        }
    }

    private static void EmitEnum(CodeWriter w, EnumModel enumModel)
    {
        w.Block($"public enum {enumModel.Name}", () =>
        {
            foreach (var v in enumModel.Values)
                w.Line($"{v.Name} = {v.Number},");
        });
    }

    private static void EmitMessage(CodeWriter w, MessageModel msg)
    {
        w.Line(GeneratorVersion.GeneratedCodeAttribute);
        w.Line($"public sealed partial class {msg.Name} : global::Google.Protobuf.IMessage<{msg.Name}>");
        w.Line("{");
        w.Open();

        EmitHeader(w, msg);
        EmitProperties(w, msg);
        w.Line("public bool IsInitialized => true;");
        w.Line();
        EmitClone(w, msg);
        w.Line();
        EmitEquals(w, msg);
        w.Line();
        EmitHashCodeAndToString(w, msg);
        w.Line();
        EmitCalculateSize(w, msg);
        w.Line();
        EmitMergeFromOther(w, msg);
        w.Line();
        EmitMergeFromInput(w, msg);
        w.Line();
        EmitWriteTo(w, msg);
        EmitRepeatedCodecs(w, msg);

        w.Close();
        w.Line("}");
    }

    private static void EmitHeader(CodeWriter w, MessageModel msg)
    {
        w.Line($"private static readonly global::Google.Protobuf.MessageParser<{msg.Name}> _parser = new(() => new {msg.Name}());");
        w.Line($"public static global::Google.Protobuf.MessageParser<{msg.Name}> Parser => _parser;");
        w.Line("public global::Google.Protobuf.Reflection.MessageDescriptor Descriptor => null!;");
        w.Line();

        foreach (var f in msg.Fields)
            w.Line($"private const uint {ConstTag(f)} = {Wire.Tag(f.Number, Wire.WireTypeFor(f.Kind))}u;");
        w.Line();
    }

    private static void EmitProperties(CodeWriter w, MessageModel msg)
    {
        foreach (var f in msg.Fields)
        {
            EmitProperty(w, f);
            w.Line();
        }
    }

    private static void EmitClone(CodeWriter w, MessageModel msg)
    {
        w.Block($"public {msg.Name} Clone()", () =>
        {
            w.Line($"var result = new {msg.Name}();");
            foreach (var f in msg.Fields)
            {
                if (f.IsRepeated)
                {
                    w.Line($"foreach (var item in {f.Name}) result.{f.Name}.Add(item);");
                }
                else if (f.IsOptional)
                {
                    // Copying the value alone is not enough: every write raises the presence flag, so an absent
                    // field would come back as one that was explicitly set to the default.
                    w.Line($"if ({PresenceName(f)}) result.{f.Name} = {f.Name};");
                }
                else if (f.Kind == FieldKind.Message)
                {
                    w.Line($"if ({f.Name} is not null) result.{f.Name} = {f.Name}.Clone();");
                }
                else
                {
                    w.Line($"result.{f.Name} = {f.Name};");
                }
            }
            w.Line("return result;");
        });
    }

    private static void EmitEquals(CodeWriter w, MessageModel msg)
    {
        w.Block("public override bool Equals(object? other)", () => w.Line($"return Equals(other as {msg.Name});"));
        w.Line();

        w.Block($"public bool Equals({msg.Name}? other)", () =>
        {
            w.Line("if (ReferenceEquals(other, null)) return false;");
            w.Line("if (ReferenceEquals(other, this)) return true;");
            foreach (var f in msg.Fields)
            {
                if (f.IsRepeated)
                {
                    w.Line($"if (!{f.Name}.Equals(other.{f.Name})) return false;");
                }
                else if (f.IsOptional)
                {
                    // Presence is part of the field's identity: a field left out is not a field set to 0.
                    w.Line($"if ({PresenceName(f)} != other.{PresenceName(f)}) return false;");
                    w.Line($"if ({PresenceName(f)} && !global::System.Collections.Generic.EqualityComparer<{FieldPropertyType(f)}>.Default.Equals({f.Name}, other.{f.Name})) return false;");
                }
                else
                {
                    w.Line($"if (!global::System.Collections.Generic.EqualityComparer<{FieldPropertyType(f)}>.Default.Equals({f.Name}, other.{f.Name})) return false;");
                }
            }
            w.Line("return true;");
        });
    }

    private static void EmitHashCodeAndToString(CodeWriter w, MessageModel msg)
    {
        w.Block("public override int GetHashCode()", () =>
        {
            w.Line("var hash = 1;");
            foreach (var f in msg.Fields)
            {
                if (f.IsRepeated)
                {
                    w.Line($"hash ^= {f.Name}.GetHashCode();");
                }
                else if (f.IsOptional)
                {
                    // Only a field that was set contributes, as protoc's own generated code does.
                    w.Line($"if ({PresenceName(f)}) hash ^= {f.Name}.GetHashCode();");
                }
                else if (IsReferenceField(f))
                {
                    w.Line($"if ({f.Name} is not null) hash ^= {f.Name}.GetHashCode();");
                }
                else
                {
                    w.Line($"hash ^= {f.Name}.GetHashCode();");
                }
            }
            w.Line("return hash;");
        });
        w.Line();

        // ToString via String.Concat (avoids interpolated-string escaping hazards)
        w.Block("public override string ToString()", () =>
        {
            w.Line("return \"[" + msg.Name + "] { \"");
            foreach (var name in msg.Fields.Select(static f => f.Name))
            {
                w.Line($"    + \"{name}=\" + {name} + \", \"");
            }
            w.Line("    + \"}\";");
        });
    }

    private static void EmitCalculateSize(CodeWriter w, MessageModel msg)
    {
        w.Block("public int CalculateSize()", () =>
        {
            w.Line("var size = 0;");
            foreach (var f in msg.Fields)
            {
                var tagSize = $"global::Google.Protobuf.CodedOutputStream.ComputeRawVarint32Size({ConstTag(f)})";

                if (f.IsRepeated)
                {
                    EmitRepeatedSizeLine(w, f, tagSize);
                }
                else if (f.IsOptional)
                {
                    // A set field is on the wire even when its value is the default, which is the only thing
                    // presence buys; an absent one costs nothing.
                    w.Line($"if ({PresenceName(f)}) size += {tagSize} + {ComputeSizeExpression(f)};");
                }
                else if (f.Kind == FieldKind.Message)
                {
                    w.Line($"if ({f.Name} is not null) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeMessageSize({f.Name});");
                }
                else if (f.Kind == FieldKind.Enum)
                {
                    w.Line($"if ({f.Name} != 0) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeInt32Size((int){f.Name});");
                }
                else if (f.Kind == FieldKind.Bytes)
                {
                    w.Line($"if ({f.Name} is not null) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeBytesSize({f.Name});");
                }
                else if (f.Kind == FieldKind.String)
                {
                    w.Line($"if ({f.Name}.Length != 0) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeStringSize({f.Name});");
                }
                else
                {
                    var guard = f.Kind == FieldKind.Bool ? $"if ({f.Name})" : $"if ({f.Name} != 0)";
                    w.Line($"{guard} size += {tagSize} + global::Google.Protobuf.CodedOutputStream.{Wire.ComputeSize(f.Kind)}({f.Name});");
                }
            }
            w.Line("return size;");
        });
    }

    private static void EmitRepeatedSizeLine(CodeWriter w, FieldModel f, string tagSize)
    {
        if (f.Kind == FieldKind.Message)
        {
            w.Line($"foreach (var item in {f.Name}) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeMessageSize(item);");
        }
        else if (f.Kind == FieldKind.Enum)
        {
            w.Line($"foreach (var item in {f.Name}) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.ComputeInt32Size((int)item);");
        }
        else
        {
            w.Line($"foreach (var item in {f.Name}) size += {tagSize} + global::Google.Protobuf.CodedOutputStream.{Wire.ComputeSize(f.Kind)}(item);");
        }
    }

    /// <summary>
    /// The size call for one value of a field, spelled the same way for a field that is always counted and one
    /// that is counted only when it was set.
    /// </summary>
    /// <remarks>
    /// An enumeration's value is an <c>int</c> on the wire, so it needs the cast; every other scalar kind has a
    /// <c>Compute…Size</c> helper that takes it as it is. Repeated fields are counted per element and name their
    /// own calls, which is why this is the singular spelling.
    /// </remarks>
    /// <param name="f">The field.</param>
    /// <returns>The expression that computes the value's size.</returns>
    private static string ComputeSizeExpression(FieldModel f)
        => f.Kind == FieldKind.Enum
            ? $"global::Google.Protobuf.CodedOutputStream.ComputeInt32Size((int){f.Name})"
            : $"global::Google.Protobuf.CodedOutputStream.{Wire.ComputeSize(f.Kind)}({f.Name})";

    private static void EmitMergeFromOther(CodeWriter w, MessageModel msg)
    {
        w.Block($"public void MergeFrom({msg.Name} other)", () =>
        {
            w.Line("if (other is null) return;");
            foreach (var f in msg.Fields)
            {
                if (f.IsRepeated)
                {
                    w.Line($"{f.Name}.Add(other.{f.Name});");
                }
                else if (f.IsOptional)
                {
                    // An absent field on the source leaves the destination as it was, which is the same rule a
                    // message field follows one branch down.
                    w.Line($"if (other.{PresenceName(f)}) {f.Name} = other.{f.Name};");
                }
                else if (f.Kind == FieldKind.Message)
                {
                    w.Line($"if (other.{f.Name} is not null) {{ if ({f.Name} is null) {f.Name} = new {FieldPropertyType(f)}(); {f.Name}.MergeFrom(other.{f.Name}); }}");
                }
                else if (f.Kind == FieldKind.String)
                {
                    w.Line($"if (other.{f.Name}.Length != 0) {f.Name} = other.{f.Name};");
                }
                else if (f.Kind == FieldKind.Bytes)
                {
                    w.Line($"if (other.{f.Name} is not null) {f.Name} = other.{f.Name};");
                }
                else
                {
                    var guard = f.Kind == FieldKind.Bool ? $"if (other.{f.Name})" : $"if (other.{f.Name} != 0)";
                    w.Line($"{guard} {f.Name} = other.{f.Name};");
                }
            }
        });
    }

    private static void EmitMergeFromInput(CodeWriter w, MessageModel msg)
    {
        w.Block("public void MergeFrom(global::Google.Protobuf.CodedInputStream input)", () =>
        {
            w.Line("uint tag;");
            w.Line("while ((tag = input.ReadTag()) != 0)");
            w.Line("{");
            w.Open();
            w.Line("switch (tag)");
            w.Line("{");
            w.Open();
            foreach (var f in msg.Fields)
            {
                w.Line($"case {ConstTag(f)}:");
                // The case body gets its own scope. Two enum fields in one message would otherwise both
                // declare "v" in the switch's scope, which does not compile (CS0128) - and a scoped case
                // body is what protoc emits too.
                w.Line("{");
                w.Open();
                EmitCaseBody(w, f);
                w.Line("break;");
                w.Close();
                w.Line("}");
            }
            w.Line("default:");
            w.Open();
            w.Line("input.SkipLastField();");
            w.Line("break;");
            w.Close();
            w.Close();
            w.Line("}");
            w.Close();
            w.Line("}");
        });
    }

    private static void EmitCaseBody(CodeWriter w, FieldModel f)
    {
        if (f.IsRepeated)
        {
            if (f.Kind == FieldKind.Message)
            {
                w.Line($"{f.Name}.AddEntriesFrom(input, _repeated_{f.Name}_codec);");
            }
            else if (f.Kind == FieldKind.Enum)
            {
                w.Line($"var v = input.ReadInt32(); {f.Name}.Add(({f.TypeName})v);");
            }
            else
            {
                w.Line($"{f.Name}.AddEntriesFrom(input, _repeated_{f.Name}_codec);");
            }
        }
        else if (f.Kind == FieldKind.Message)
        {
            w.Line($"if ({f.Name} is null) {f.Name} = new {FieldPropertyType(f)}();");
            w.Line($"input.ReadMessage({f.Name});");
        }
        else if (f.Kind == FieldKind.Enum)
        {
            w.Line($"var v = input.ReadInt32(); {f.Name} = ({f.TypeName})v;");
        }
        else
        {
            w.Line($"{f.Name} = input.{Wire.ReadCall(f.Kind)};");
        }
    }

    private static void EmitWriteTo(CodeWriter w, MessageModel msg)
    {
        w.Block("public void WriteTo(global::Google.Protobuf.CodedOutputStream output)", () =>
        {
            foreach (var f in msg.Fields)
            {
                if (f.IsRepeated)
                {
                    EmitRepeatedWriteLine(w, f);
                }
                else if (f.IsOptional)
                {
                    // Written whenever it was set, even if the value is the default: that is what the receiver
                    // needs in order to tell the two apart.
                    w.Line($"if ({PresenceName(f)}) {{ output.WriteRawTag({RawTagArgs(f)}); {WriteValueExpression(f)} }}");
                }
                else if (f.Kind == FieldKind.Message)
                {
                    w.Line($"if ({f.Name} is not null) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteMessage({f.Name}); }}");
                }
                else if (f.Kind == FieldKind.Enum)
                {
                    w.Line($"if ({f.Name} != 0) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteInt32((int){f.Name}); }}");
                }
                else if (f.Kind == FieldKind.Bytes)
                {
                    w.Line($"if ({f.Name} is not null) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteBytes({f.Name}); }}");
                }
                else if (f.Kind == FieldKind.String)
                {
                    w.Line($"if ({f.Name}.Length != 0) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteString({f.Name}); }}");
                }
                else
                {
                    var guard = f.Kind == FieldKind.Bool ? $"if ({f.Name})" : $"if ({f.Name} != 0)";
                    w.Line($"{guard} {{ output.WriteRawTag({RawTagArgs(f)}); output.{Wire.WriteCall(f.Kind)}({f.Name}); }}");
                }
            }
        });
    }

    private static void EmitRepeatedWriteLine(CodeWriter w, FieldModel f)
    {
        if (f.Kind == FieldKind.Message)
        {
            w.Line($"foreach (var item in {f.Name}) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteMessage(item); }}");
        }
        else if (f.Kind == FieldKind.Enum)
        {
            w.Line($"foreach (var item in {f.Name}) {{ output.WriteRawTag({RawTagArgs(f)}); output.WriteInt32((int)item); }}");
        }
        else
        {
            w.Line($"foreach (var item in {f.Name}) {{ output.WriteRawTag({RawTagArgs(f)}); output.{Wire.WriteCall(f.Kind)}(item); }}");
        }
    }

    private static void EmitRepeatedCodecs(CodeWriter w, MessageModel msg)
    {
        foreach (var f in msg.Fields)
        {
            if (!f.IsRepeated) continue;
            if (f.Kind == FieldKind.Message)
            {
                w.Line($"private static readonly global::Google.Protobuf.FieldCodec<{FieldPropertyType(f)}> _repeated_{f.Name}_codec = global::Google.Protobuf.FieldCodec.ForMessage({ConstTag(f)}, {FieldPropertyType(f)}.Parser);");
            }
            else if (f.Kind == FieldKind.Enum)
            {
                w.Line($"private static readonly global::Google.Protobuf.FieldCodec<{f.TypeName}> _repeated_{f.Name}_codec = global::Google.Protobuf.FieldCodec.ForEnum({ConstTag(f)}, x => (int)x, x => ({f.TypeName})x);");
            }
            else
            {
                w.Line($"private static readonly global::Google.Protobuf.FieldCodec<{f.CsType}> _repeated_{f.Name}_codec = global::Google.Protobuf.FieldCodec.{Wire.FieldCodecFactory(f.Kind)}({ConstTag(f)});");
            }
        }
    }

    private static void EmitProperty(CodeWriter w, FieldModel f)
    {
        if (f.IsRepeated)
        {
            w.Line($"public global::Google.Protobuf.Collections.RepeatedField<{FieldPropertyType(f)}> {f.Name} {{ get; }} = new();");
            return;
        }
        if (f.IsOptional)
        {
            EmitOptionalProperty(w, f);
            return;
        }
        if (f.Kind == FieldKind.Message || f.Kind == FieldKind.Bytes)
        {
            w.Line($"public {FieldPropertyType(f)} {f.Name} {{ get; set; }} = null!;");
            return;
        }
        if (f.Kind == FieldKind.String)
        {
            // C# 14's field keyword: the compiler synthesizes the backing field, so the emitted type declares none.
            // The read still answers the protobuf default, because a string is never null on the wire - and that
            // fallback is what lets the property be non-nullable while the field behind it can still be unset.
            // The presence members further down cannot use it: Clear{Field} is a separate method, and `field`
            // only means anything inside the property's own accessors.
            w.Line($"public {FieldPropertyType(f)} {f.Name}");
            w.Line("{");
            w.Open();
            w.Line("get => field ?? string.Empty;");
            w.Line("set => field = value;");
            w.Close();
            w.Line("}");
            return;
        }
        w.Line($"public {FieldPropertyType(f)} {f.Name} {{ get; set; }}");
    }

    /// <summary>
    /// Writes a scalar with explicit presence - a proto3 <c>optional</c> field - the way protoc writes one: a
    /// value, a flag saying whether it was set, and <c>Has</c>/<c>Clear</c> members to read or reset that flag.
    /// </summary>
    /// <remarks>
    /// The value lives in a backing field rather than an auto-property, because every write has to raise the flag
    /// as well. That flag is the whole point of the mapping: a proto3 scalar has no presence of its own, so before
    /// this the contract's <c>nullable: true</c> arrived as a 0 or an empty string that a consumer could not tell
    /// from a value nobody had sent. A string or a <c>bytes</c> field keeps a nullable backing field and reads it
    /// back as the protobuf default, exactly as the other reference-typed fields do.
    /// <para>
    /// C# 14's <c>field</c> keyword - which the plain string property above uses to drop its backing field - cannot
    /// replace it here: <c>Clear{Field}()</c> is a separate method that has to write the value, and <c>field</c>
    /// only exists inside the property's own accessors. The presence members are the reason this path keeps a real
    /// field, not an accident of the emitter.
    /// </para>
    /// </remarks>
    /// <param name="w">The writer.</param>
    /// <param name="f">The field.</param>
    private static void EmitOptionalProperty(CodeWriter w, FieldModel f)
    {
        var backing = IsNullableBacking(f) ? "_field_" + f.Name : "_value_" + f.Name;
        var backingType = IsNullableBacking(f) ? FieldPropertyType(f) + "?" : FieldPropertyType(f);

        w.Line($"private {backingType} {backing};");
        w.Line($"private bool _has_{f.Name};");
        w.Line();
        w.Line($"public bool {PresenceName(f)} => _has_{f.Name};");
        w.Line();
        w.Line($"public void Clear{f.Name}()");
        w.Line("{");
        w.Open();
        w.Line($"_has_{f.Name} = false;");
        w.Line($"{backing} = {(IsNullableBacking(f) ? "null" : "default")};");
        w.Close();
        w.Line("}");
        w.Line();
        w.Line($"public {FieldPropertyType(f)} {f.Name}");
        w.Line("{");
        w.Open();
        w.Line(IsNullableBacking(f)
            ? $"get {{ return {backing} ?? {EmptyValue(f)}; }}"
            : $"get {{ return {backing}; }}");
        w.Line($"set {{ {backing} = value; _has_{f.Name} = true; }}");
        w.Close();
        w.Line("}");
    }

    /// <summary>
    /// The member that says whether an optional field was set. Answered in one place, because the gateway asks the
    /// same question of the same field and used to answer it again by comparing the value with its default.
    /// </summary>
    /// <param name="f">The field.</param>
    /// <returns>The property name.</returns>
    internal static string PresenceName(FieldModel f) => "Has" + f.Name;

    /// <summary>True when a field's value is held in a nullable backing field, as strings and bytes are.</summary>
    /// <param name="f">The field.</param>
    /// <returns>Whether the backing field is a reference.</returns>
    private static bool IsNullableBacking(FieldModel f)
        => f.Kind is FieldKind.String or FieldKind.Bytes;

    /// <summary>The value a nullable backing field reads back as when it was never set.</summary>
    /// <param name="f">The field.</param>
    /// <returns>The protobuf default, spelled as C#.</returns>
    private static string EmptyValue(FieldModel f)
        => f.Kind == FieldKind.Bytes ? "global::Google.Protobuf.ByteString.Empty" : "string.Empty";

    private static readonly System.Collections.Generic.Dictionary<string, string> WellKnownCsTypes = new()
    {
        ["google.protobuf.Struct"] = "global::Google.Protobuf.WellKnownTypes.Struct",
        ["google.protobuf.Value"] = "global::Google.Protobuf.WellKnownTypes.Value"
    };

    /// <summary>
    /// The C# type of one value of a field: what a property, a comparator, a codec and a merge all name. A message
    /// field's proto name is not its C# name when the field is a well-known type, because those are declared
    /// outside every file this generator writes.
    /// </summary>
    /// <remarks>
    /// The one place the question is answered. The client's convenience overloads used to work it out again and
    /// named the proto type for a message or an enum field, which is the same string as the C# type for every
    /// message this generator declares itself - and a type that does not exist for the ones it does not, so a
    /// convenience overload over a free-form response emitted <c>Task&lt;google.protobuf.Struct&gt;</c> and the build
    /// failed with <c>CS0246</c> inside a generated file.
    /// </remarks>
    /// <param name="f">The field.</param>
    /// <returns>The C# type of one value of it.</returns>
    internal static string FieldPropertyType(FieldModel f)
    {
        if (f.Kind == FieldKind.Message)
        {
            if (f.TypeName is { } protoName && WellKnownCsTypes.TryGetValue(protoName, out var wellKnownCs))
            {
                return wellKnownCs;
            }

            return f.TypeName ?? f.CsType;
        }

        if (f.Kind == FieldKind.Enum)
        {
            return f.TypeName ?? "int";
        }

        return f.CsType;
    }

    private static bool IsReferenceField(FieldModel f)
        => f.Kind is FieldKind.Message or FieldKind.Bytes || (f.Kind == FieldKind.String && !f.IsRepeated);

    private static string ConstTag(FieldModel f) => "Tag_" + f.Number + "_" + f.Name;

    /// <summary>
    /// The call that writes one value of a field, with the cast an enumeration's <c>int</c> value needs.
    /// </summary>
    /// <param name="f">The field.</param>
    /// <returns>The statement, semicolon included.</returns>
    private static string WriteValueExpression(FieldModel f)
        => f.Kind == FieldKind.Enum
            ? $"output.WriteInt32((int){f.Name});"
            : $"output.{Wire.WriteCall(f.Kind)}({f.Name});";

    /// <summary>
    /// Produces the decimal byte arguments for <c>output.WriteRawTag(...)</c> by encoding
    /// the full tag (field number + wire type) as a base-128 varint. This avoids relying on
    /// implicit uint-to-byte constant conversions (which the compiler rejects for uint).
    /// </summary>
    private static string RawTagArgs(FieldModel f)
    {
        var tag = (uint)Wire.Tag(f.Number, Wire.WireTypeFor(f.Kind));
        var bytes = new System.Collections.Generic.List<byte>(5);
        while (tag >= 0x80)
        {
            bytes.Add((byte)(tag | 0x80));
            tag >>= 7;
        }
        bytes.Add((byte)tag);
        return string.Join(", ", bytes.Select(b => b.ToString(System.Globalization.CultureInfo.InvariantCulture)));
    }
}
