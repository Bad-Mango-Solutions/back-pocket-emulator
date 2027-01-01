// <copyright file="D64Assembler.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Assembler;

using System.Text;

using BadMango.Emulator.Emulation.Cpu;

/// <summary>
/// In-memory D64 firmware assembler used by the CLI and tests.
/// </summary>
public static class D64Assembler
{
    /// <summary>The default assembly origin.</summary>
    public const ulong DefaultOrigin = 0x1000;

    /// <summary>The last firmware payload address.</summary>
    public const ulong MaxAddress = 0x7FFFF;

    /// <summary>The maximum payload length in bytes.</summary>
    public const int MaxPayloadLength = 520192;

    private const int MaxIncludeDepth = 32;

    /// <summary>
    /// Assembles D64 source text.
    /// </summary>
    /// <param name="sourceText">The root source text.</param>
    /// <param name="sourcePath">The root source path used in diagnostics and include resolution.</param>
    /// <param name="sourceReader">The reader used for included files.</param>
    /// <returns>The assembly result.</returns>
    public static D64AssemblyResult Assemble(string sourceText, string sourcePath, ID64SourceReader sourceReader)
    {
        ArgumentNullException.ThrowIfNull(sourceText);
        ArgumentException.ThrowIfNullOrEmpty(sourcePath);
        ArgumentNullException.ThrowIfNull(sourceReader);

        Session session = new(sourcePath, sourceReader);
        return session.Run(sourceText);
    }

    private sealed class Session
    {
        private readonly string rootPath;
        private readonly string rootDirectory;
        private readonly ID64SourceReader sourceReader;
        private readonly List<D64Diagnostic> diagnostics = [];
        private readonly Dictionary<string, SymbolEntry> symbols = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<byte> payload = [];
        private readonly HashSet<string> includeStack = new(StringComparer.Ordinal);
        private readonly HashSet<string> constantNames = new(StringComparer.OrdinalIgnoreCase);
        private ulong location = DefaultOrigin;
        private string? currentGlobal;
        private bool passFailed;

        public Session(string sourcePath, ID64SourceReader reader)
        {
            rootPath = sourcePath;
            string? directory = Path.GetDirectoryName(sourcePath);
            rootDirectory = string.IsNullOrEmpty(directory) ? "." : directory;
            sourceReader = reader;
        }

        public D64AssemblyResult Run(string sourceText)
        {
            includeStack.Add(Path.GetFullPath(rootPath));
            List<D64Statement>? statements = ParseFile(sourceText, DisplayPath(rootPath), isRoot: true);
            if (diagnostics.Count > 0 || statements is null)
            {
                return Fail();
            }

            CollectConstantNames(statements, includeDepth: 0);
            if (diagnostics.Count > 0)
            {
                return Fail();
            }

            Walk(statements, firstPass: true, includeDepth: 0);
            if (diagnostics.Count > 0)
            {
                return Fail();
            }

            location = DefaultOrigin;
            payload.Clear();
            currentGlobal = null;
            Walk(statements, firstPass: false, includeDepth: 0);
            ResolveRemainingConstants();
            if (diagnostics.Count > 0)
            {
                return Fail();
            }

            List<D64Symbol> outputSymbols = [];
            foreach (SymbolEntry entry in symbols.Values)
            {
                outputSymbols.Add(new D64Symbol(entry.OutputName, ToUInt64(entry.Value ?? 0), entry.Kind));
            }

            return new D64AssemblyResult(true, [.. payload], D64OutputWriter.WriteSymbols(outputSymbols), []);
        }

        private static bool FitsData(Int128 value, int width)
        {
            int bits = width * 8;
            Int128 min = -(Int128.One << (bits - 1));
            Int128 max = (Int128.One << bits) - 1;
            return value >= min && value <= max;
        }

        private static bool FitsSigned32(Int128 value)
        {
            return value >= int.MinValue && value <= int.MaxValue;
        }

        private static bool FitsSigned64(Int128 value)
        {
            return value >= long.MinValue && value <= long.MaxValue;
        }

        private static bool TryScaleLog2(Int128 scale, out byte scaleLog2)
        {
            if (scale == 1)
            {
                scaleLog2 = 0;
                return true;
            }

            if (scale == 2)
            {
                scaleLog2 = 1;
                return true;
            }

            if (scale == 4)
            {
                scaleLog2 = 2;
                return true;
            }

            if (scale == 8)
            {
                scaleLog2 = 3;
                return true;
            }

            scaleLog2 = 0;
            return false;
        }

        private static ulong ToUInt64(Int128 value)
        {
            return unchecked((ulong)value);
        }

        private static string LocalKey(string scope, int number) => scope + "\0" + number;

        private static bool IsReservedName(string name)
        {
            if (D64Parser.TryParseRegister(name, out _))
            {
                return true;
            }

            if (D64Parser.TryParseSystemRegister(name, out _))
            {
                return true;
            }

            return name.Equals("PC", StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsImplied(string mnemonic)
        {
            return mnemonic is "NOP" or "RET" or "RETX" or "EI" or "DI" or "IRET" or "HVCALL" or "HALT";
        }

        private static bool IsBranch(string mnemonic)
        {
            return mnemonic is "B" or "BEQ" or "BNE" or "BCS" or "BCC" or "BMI" or "BPL" or "BVS" or "BVC";
        }

        private static bool IsMemory(string mnemonic)
        {
            return mnemonic is "LD8" or "LD16" or "LD32" or "LD64" or "ST8" or "ST16" or "ST32" or "ST64";
        }

        private void CollectConstantNames(List<D64Statement> statements, int includeDepth)
        {
            foreach (D64Statement statement in statements)
            {
                if (statement.Kind == D64StatementKind.Equate && statement.Label is not null)
                {
                    constantNames.Add(statement.Label.Name);
                }

                if (statement.Kind == D64StatementKind.Directive
                    && statement.Operator.Equals(".INCLUDE", StringComparison.OrdinalIgnoreCase))
                {
                    if (statement.IncludedStatements is null && !TryLoadInclude(statement, includeDepth))
                    {
                        continue;
                    }

                    if (statement.IncludedStatements is not null)
                    {
                        CollectConstantNames(statement.IncludedStatements, includeDepth + 1);
                    }
                }
            }
        }

        private bool ExpressionContainsLabel(D64Expression expression)
        {
            switch (expression)
            {
                case D64SymbolExpression symbol:
                    return symbol.LocalNumber != 0 || !constantNames.Contains(symbol.Name);
                case D64UnaryExpression unary:
                    return ExpressionContainsLabel(unary.Operand);
                case D64BinaryExpression binary:
                    return ExpressionContainsLabel(binary.Left) || ExpressionContainsLabel(binary.Right);
                default:
                    return false;
            }
        }

        private List<D64Statement>? ParseFile(string sourceText, string displayPath, bool isRoot)
        {
            D64Lexer lexer = new(sourceText, displayPath, diagnostics);
            List<D64Token> tokens = lexer.Tokenize();
            D64Parser parser = new(tokens, displayPath, diagnostics);
            List<D64Statement> statements = parser.Parse();
            if (isRoot)
            {
                ValidateRootCpu(statements, displayPath);
            }

            return statements;
        }

        private void ValidateRootCpu(List<D64Statement> statements, string displayPath)
        {
            foreach (D64Statement statement in statements)
            {
                if (statement.Label is not null)
                {
                    diagnostics.Add(new D64Diagnostic(displayPath, statement.Line, statement.Column, "The first non-comment token of the root file must be .CPU \"D64\"."));
                    return;
                }

                if (statement.Kind == D64StatementKind.Empty)
                {
                    continue;
                }

                if (statement.Kind != D64StatementKind.Directive
                    || !statement.Operator.Equals(".CPU", StringComparison.OrdinalIgnoreCase)
                    || statement.Operands.Count != 1
                    || statement.Operands[0] is not D64StringOperand cpu
                    || !cpu.Value.Equals("D64", StringComparison.OrdinalIgnoreCase))
                {
                    diagnostics.Add(new D64Diagnostic(displayPath, statement.Line, statement.Column, "The first non-comment token of the root file must be .CPU \"D64\"."));
                }

                return;
            }

            diagnostics.Add(new D64Diagnostic(displayPath, 1, 1, "The first non-comment token of the root file must be .CPU \"D64\"."));
        }

        private void Walk(List<D64Statement> statements, bool firstPass, int includeDepth)
        {
            foreach (D64Statement statement in statements)
            {
                ulong lineAddress = location;
                if (firstPass && statement.Label is not null && statement.Kind != D64StatementKind.Equate)
                {
                    DefineLabel(statement, lineAddress);
                }

                if (!firstPass && statement.Label is not null && statement.Label.LocalNumber == 0 && statement.Kind != D64StatementKind.Equate)
                {
                    currentGlobal = statement.Label.Name;
                }

                switch (statement.Kind)
                {
                    case D64StatementKind.Empty:
                        break;
                    case D64StatementKind.Equate:
                        HandleEquate(statement, firstPass);
                        break;
                    case D64StatementKind.Directive:
                        HandleDirective(statement, firstPass, includeDepth, lineAddress);
                        break;
                    case D64StatementKind.Instruction:
                        HandleInstruction(statement, firstPass, lineAddress);
                        break;
                }
            }
        }

        private void DefineLabel(D64Statement statement, ulong lineAddress)
        {
            D64LabelDefinition label = statement.Label!;
            if (label.LocalNumber != 0)
            {
                if (currentGlobal is null)
                {
                    AddError(statement.File, label.Line, label.Column, "A local label requires a preceding global label.");
                    return;
                }

                string key = LocalKey(currentGlobal, label.LocalNumber);
                if (symbols.ContainsKey(key))
                {
                    AddError(statement.File, label.Line, label.Column, "Duplicate symbol definition.");
                    return;
                }

                symbols[key] = new SymbolEntry(currentGlobal + "." + label.Name, D64SymbolKind.Label, lineAddress, null);
                return;
            }

            if (IsReservedName(label.Name))
            {
                AddError(statement.File, label.Line, label.Column, "Symbol name is reserved.");
                return;
            }

            if (symbols.ContainsKey(label.Name))
            {
                AddError(statement.File, label.Line, label.Column, "Duplicate symbol definition.");
                return;
            }

            currentGlobal = label.Name;
            symbols[label.Name] = new SymbolEntry(label.Name, D64SymbolKind.Label, lineAddress, null);
        }

        private void HandleEquate(D64Statement statement, bool firstPass)
        {
            if (statement.Label is null || statement.EquateExpression is null)
            {
                return;
            }

            if (firstPass)
            {
                if (IsReservedName(statement.Label.Name))
                {
                    AddError(statement.File, statement.Label.Line, statement.Label.Column, "Symbol name is reserved.");
                    return;
                }

                if (symbols.ContainsKey(statement.Label.Name))
                {
                    AddError(statement.File, statement.Label.Line, statement.Label.Column, "Duplicate symbol definition.");
                    return;
                }

                symbols[statement.Label.Name] = new SymbolEntry(
                    statement.Label.Name,
                    D64SymbolKind.Constant,
                    null,
                    statement.EquateExpression,
                    location,
                    currentGlobal);
                return;
            }

            ResolveConstant(statement.Label.Name, statement);
        }

        private void HandleDirective(D64Statement statement, bool firstPass, int includeDepth, ulong lineAddress)
        {
            string name = statement.Operator.ToUpperInvariant();
            switch (name)
            {
                case ".CPU":
                    HandleCpu(statement);
                    break;
                case ".ORG":
                    HandleOrg(statement, firstPass, lineAddress);
                    break;
                case ".INCLUDE":
                    HandleInclude(statement, firstPass, includeDepth);
                    break;
                case ".BYTE":
                case ".DB":
                    HandleData(statement, firstPass, lineAddress, 1, allowStrings: true);
                    break;
                case ".WORD":
                case ".DW":
                    HandleData(statement, firstPass, lineAddress, 2, allowStrings: false);
                    break;
                case ".LONG":
                    HandleData(statement, firstPass, lineAddress, 4, allowStrings: false);
                    break;
                case ".QUAD":
                    HandleData(statement, firstPass, lineAddress, 8, allowStrings: false);
                    break;
                case ".SPACE":
                case ".DS":
                    HandleSpace(statement, firstPass, lineAddress);
                    break;
                default:
                    AddError(statement.File, statement.Line, statement.Column, $"Unknown directive '{statement.Operator}'.");
                    break;
            }
        }

        private void HandleCpu(D64Statement statement)
        {
            if (statement.Operands.Count != 1 || statement.Operands[0] is not D64StringOperand cpu)
            {
                AddError(statement.File, statement.Line, statement.Column, "Expected .CPU \"D64\".");
                return;
            }

            if (!cpu.Value.Equals("D64", StringComparison.OrdinalIgnoreCase))
            {
                AddError(statement.File, statement.Operands[0].Line, statement.Operands[0].Column, "Only .CPU \"D64\" is supported.");
            }
        }

        private void HandleOrg(D64Statement statement, bool firstPass, ulong lineAddress)
        {
            if (statement.Operands.Count != 1 || statement.Operands[0] is not D64ExpressionOperand operand)
            {
                AddError(statement.File, statement.Line, statement.Column, ".ORG requires one constant expression.");
                return;
            }

            if (!TryEvaluate(operand.Expression, statement, lineAddress, firstPassOnly: true, out Int128 value))
            {
                return;
            }

            if (value < 0 || value > ulong.MaxValue)
            {
                AddError(statement.File, operand.Line, operand.Column, ".ORG address is out of range.");
                return;
            }

            ulong target = (ulong)value;
            if (target < location)
            {
                AddError(statement.File, operand.Line, operand.Column, ".ORG cannot move before the current location.");
                return;
            }

            if (firstPass)
            {
                location = target;
                return;
            }

            while (location < target)
            {
                if (!TryEmitByte(statement, 0))
                {
                    return;
                }
            }
        }

        private void HandleInclude(D64Statement statement, bool firstPass, int includeDepth)
        {
            if (statement.IncludePath is null)
            {
                AddError(statement.File, statement.Line, statement.Column, ".INCLUDE requires a quoted path.");
                return;
            }

            if (statement.IncludedStatements is null && !TryLoadInclude(statement, includeDepth))
            {
                return;
            }

            string canonical = Path.GetFullPath(statement.ResolvedIncludePath ?? statement.IncludePath!);
            if (!includeStack.Add(canonical))
            {
                AddError(statement.File, statement.Line, statement.Column, "Include cycle detected.");
                return;
            }

            Walk(statement.IncludedStatements!, firstPass, includeDepth + 1);
            includeStack.Remove(canonical);
        }

        private bool TryLoadInclude(D64Statement statement, int includeDepth)
        {
            if (includeDepth >= MaxIncludeDepth)
            {
                AddError(statement.File, statement.Line, statement.Column, "Include nesting is deeper than 32.");
                return false;
            }

            string includePath = statement.IncludePath!;
            string normalized = includePath.Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            if (Path.IsPathRooted(normalized) || Path.IsPathRooted(includePath))
            {
                AddError(statement.File, statement.Line, statement.Column, "Rooted include paths are not allowed.");
                return false;
            }

            string containingDirectory = ContainingDirectory(statement.File);
            string resolved = Path.Join(containingDirectory, normalized);
            string canonical = Path.GetFullPath(resolved);
            if (includeStack.Contains(canonical))
            {
                AddError(statement.File, statement.Line, statement.Column, "Include cycle detected.");
                return false;
            }

            string text;
            try
            {
                if (!sourceReader.TryRead(resolved, out text) && !sourceReader.TryRead(canonical, out text))
                {
                    AddError(statement.File, statement.Line, statement.Column, "Included file was not found.");
                    return false;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DecoderFallbackException or ArgumentException)
            {
                AddError(statement.File, statement.Line, statement.Column, "Included file could not be read: " + ex.Message);
                return false;
            }

            string display = DisplayPath(resolved);
            statement.ResolvedIncludePath = resolved;
            statement.IncludedStatements = ParseFile(text, display, isRoot: false);
            return statement.IncludedStatements is not null;
        }

        private void HandleData(D64Statement statement, bool firstPass, ulong lineAddress, int width, bool allowStrings)
        {
            if (statement.Operands.Count == 0)
            {
                AddError(statement.File, statement.Line, statement.Column, "Data directives require one or more values.");
                return;
            }

            foreach (D64Operand operand in statement.Operands)
            {
                if (operand is D64StringOperand text)
                {
                    if (!allowStrings)
                    {
                        AddError(statement.File, operand.Line, operand.Column, "Strings are allowed only in .BYTE and .DB.");
                        continue;
                    }

                    foreach (char character in text.Value)
                    {
                        if (character > 0x7F)
                        {
                            AddError(statement.File, operand.Line, operand.Column, "Strings must be ASCII.");
                            break;
                        }

                        if (firstPass)
                        {
                            location++;
                        }
                        else if (!TryEmitByte(statement, (byte)character))
                        {
                            return;
                        }
                    }

                    continue;
                }

                if (operand is not D64ExpressionOperand expression)
                {
                    AddError(statement.File, operand.Line, operand.Column, "Expected a data expression.");
                    continue;
                }

                if (firstPass)
                {
                    location += (ulong)width;
                    continue;
                }

                if (!TryEvaluate(expression.Expression, statement, lineAddress, firstPassOnly: false, out Int128 value))
                {
                    continue;
                }

                if (!FitsData(value, width))
                {
                    AddError(statement.File, operand.Line, operand.Column, "Data value is out of range.");
                    continue;
                }

                ulong bits = ToUInt64(value);
                for (int i = 0; i < width; i++)
                {
                    if (!TryEmitByte(statement, (byte)(bits >> (8 * i))))
                    {
                        return;
                    }
                }
            }
        }

        private void HandleSpace(D64Statement statement, bool firstPass, ulong lineAddress)
        {
            if (statement.Operands.Count != 1 || statement.Operands[0] is not D64ExpressionOperand operand)
            {
                AddError(statement.File, statement.Line, statement.Column, ".SPACE requires one constant.");
                return;
            }

            if (!TryEvaluate(operand.Expression, statement, lineAddress, firstPassOnly: true, out Int128 value))
            {
                return;
            }

            if (value < 0 || value > int.MaxValue)
            {
                AddError(statement.File, operand.Line, operand.Column, ".SPACE count is out of range.");
                return;
            }

            int count = (int)value;
            if (firstPass)
            {
                location += (ulong)count;
                return;
            }

            for (int i = 0; i < count; i++)
            {
                if (!TryEmitByte(statement, 0))
                {
                    return;
                }
            }
        }

        private void HandleInstruction(D64Statement statement, bool firstPass, ulong lineAddress)
        {
            if (!TrySelectInstruction(statement, out D64InstructionDefinition definition, out byte form, out _))
            {
                return;
            }

            int length = D64Encoder.GetD64Length(definition, form);
            if (firstPass)
            {
                location += (ulong)length;
                return;
            }

            EncodeInstruction(statement, definition, form, lineAddress, length);
        }

        private bool TrySelectInstruction(
            D64Statement statement,
            out D64InstructionDefinition definition,
            out byte form,
            out string mnemonic)
        {
            definition = null!;
            form = 0;
            mnemonic = statement.Operator;
            if (mnemonic.Equals("HCALL", StringComparison.OrdinalIgnoreCase))
            {
                AddError(statement.File, statement.Line, statement.Column, "Unknown instruction 'HCALL'.");
                return false;
            }

            if (!D64MnemonicLookup.TryGetByMnemonic(mnemonic, out IReadOnlyList<D64InstructionDefinition> matches))
            {
                AddError(statement.File, statement.Line, statement.Column, $"Unknown instruction '{mnemonic}'.");
                return false;
            }

            if (mnemonic.Equals("JMP", StringComparison.OrdinalIgnoreCase) || mnemonic.Equals("CALL", StringComparison.OrdinalIgnoreCase))
            {
                return TrySelectJump(statement, matches, out definition, out form);
            }

            definition = matches[0];
            if (!RejectIllegalForm3(statement, definition))
            {
                return false;
            }

            return TrySelectForm(statement, definition, out form);
        }

        private bool TrySelectJump(
            D64Statement statement,
            IReadOnlyList<D64InstructionDefinition> matches,
            out D64InstructionDefinition definition,
            out byte form)
        {
            form = 0;
            bool indirect = statement.Operands.Count == 1 && statement.Operands[0] is D64MemoryOperand;
            byte opcode = statement.Operator.Equals("CALL", StringComparison.OrdinalIgnoreCase)
                ? (indirect ? (byte)49 : (byte)34)
                : (indirect ? (byte)48 : (byte)33);
            definition = matches[0];
            foreach (D64InstructionDefinition match in matches)
            {
                if (match.Opcode == opcode)
                {
                    definition = match;
                    break;
                }
            }

            if (statement.Operands.Count != 1)
            {
                AddError(statement.File, statement.Line, statement.Column, "Expected one jump or call operand.");
                return false;
            }

            if (statement.Operands[0] is D64RegisterOperand)
            {
                form = 0;
                return true;
            }

            if (statement.Operands[0] is D64ExpressionOperand)
            {
                form = 2;
                return true;
            }

            if (statement.Operands[0] is D64MemoryOperand memory)
            {
                return TrySelectMemoryForm(statement, definition, memory, allowAbsolute: true, allowPcRelative: false, out form);
            }

            AddError(statement.File, statement.Operands[0].Line, statement.Operands[0].Column, "Unsupported operand.");
            return false;
        }

        private bool TrySelectForm(D64Statement statement, D64InstructionDefinition definition, out byte form)
        {
            form = 0;
            string mnemonic = definition.Mnemonic;
            if (IsImplied(mnemonic))
            {
                if (statement.Operands.Count != 0)
                {
                    AddError(statement.File, statement.Line, statement.Column, $"{mnemonic} takes no operands.");
                    return false;
                }

                form = 0;
                return true;
            }

            if (IsBranch(mnemonic))
            {
                if (statement.Operands.Count != 1 || statement.Operands[0] is not D64ExpressionOperand expression)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected a branch target.");
                    return false;
                }

                form = IsRelativeTarget(expression.Expression) ? (byte)1 : (byte)2;
                return true;
            }

            if (IsMemory(mnemonic))
            {
                if (statement.Operands.Count != 2 || statement.Operands[0] is not D64RegisterOperand || statement.Operands[1] is not D64MemoryOperand memory)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected a register and a memory operand.");
                    return false;
                }

                return TrySelectMemoryForm(statement, definition, memory, allowAbsolute: true, allowPcRelative: false, out form);
            }

            if (mnemonic == "LEA")
            {
                return TrySelectLea(statement, definition, out form);
            }

            if (mnemonic is "MOVE" or "FILL")
            {
                return TrySelectBlock(statement, mnemonic, out form);
            }

            return TrySelectRegisterForm(statement, definition, out form);
        }

        private bool IsRelativeTarget(D64Expression expression)
        {
            bool containsLabel = ExpressionContainsLabel(expression);
            bool ignoredLabel = false;
            bool containsCurrent = false;
            expression.InspectReferences(ref ignoredLabel, ref containsCurrent);
            return containsLabel || containsCurrent;
        }

        private bool TrySelectLea(D64Statement statement, D64InstructionDefinition definition, out byte form)
        {
            form = 0;
            if (statement.Operands.Count != 2 || statement.Operands[0] is not D64RegisterOperand)
            {
                AddError(statement.File, statement.Line, statement.Column, "Expected LEA Rd and an address operand.");
                return false;
            }

            if (statement.Operands[1] is D64ExpressionOperand)
            {
                form = 2;
                return true;
            }

            if (statement.Operands[1] is D64MemoryOperand memory)
            {
                if (memory.Kind == D64MemoryKind.Absolute)
                {
                    AddError(statement.File, memory.Line, memory.Column, "LEA does not accept an absolute memory operand.");
                    return false;
                }

                return TrySelectMemoryForm(statement, definition, memory, allowAbsolute: false, allowPcRelative: true, out form);
            }

            AddError(statement.File, statement.Operands[1].Line, statement.Operands[1].Column, "Unsupported LEA operand.");
            return false;
        }

        private bool TrySelectBlock(D64Statement statement, string mnemonic, out byte form)
        {
            form = 1;
            if (mnemonic == "MOVE")
            {
                if (statement.Operands.Count != 3
                    || statement.Operands[0] is not D64MemoryOperand destination
                    || statement.Operands[1] is not D64MemoryOperand source
                    || statement.Operands[2] is not D64RegisterOperand count)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected MOVE [Rd], [Rs], Rc.");
                    return false;
                }

                if (destination.Kind != D64MemoryKind.Register || source.Kind != D64MemoryKind.Register)
                {
                    AddError(statement.File, statement.Line, statement.Column, "MOVE requires [Rd] and [Rs] register memory operands.");
                    return false;
                }

                return RejectOverlap(statement, destination.BaseRegister, source.BaseRegister, count.Register, allowEqualAddresses: true);
            }

            if (statement.Operands.Count != 3
                || statement.Operands[0] is not D64MemoryOperand fillDestination
                || statement.Operands[1] is not D64RegisterOperand fillValue
                || statement.Operands[2] is not D64RegisterOperand fillCount)
            {
                AddError(statement.File, statement.Line, statement.Column, "Expected FILL [Rd], Rs, Rc.");
                return false;
            }

            if (fillDestination.Kind != D64MemoryKind.Register)
            {
                AddError(statement.File, fillDestination.Line, fillDestination.Column, "FILL requires an [Rd] register memory operand.");
                return false;
            }

            return RejectOverlap(statement, fillDestination.BaseRegister, fillValue.Register, fillCount.Register, allowEqualAddresses: false);
        }

        private bool RejectOverlap(D64Statement statement, byte rd, byte rs, byte rc, bool allowEqualAddresses)
        {
            bool addressesEqual = rd == rs;
            bool countOverlaps = rd == rc || rs == rc;
            if (countOverlaps || (addressesEqual && !allowEqualAddresses))
            {
                AddError(statement.File, statement.Line, statement.Column, "Overlapping registers are not allowed.");
                return false;
            }

            return true;
        }

        private bool TrySelectMemoryForm(
            D64Statement statement,
            D64InstructionDefinition definition,
            D64MemoryOperand memory,
            bool allowAbsolute,
            bool allowPcRelative,
            out byte form)
        {
            form = 0;
            if (memory.Kind == D64MemoryKind.PcRelative)
            {
                if (!allowPcRelative)
                {
                    AddError(statement.File, memory.Line, memory.Column, "PC-relative memory is valid only for LEA.");
                    return false;
                }

                form = 2;
                return true;
            }

            if (memory.Kind == D64MemoryKind.Absolute && !allowAbsolute)
            {
                AddError(statement.File, memory.Line, memory.Column, "Absolute memory is not valid for this instruction.");
                return false;
            }

            if (memory.Kind == D64MemoryKind.Indexed && !definition.IsLegalForm(3))
            {
                AddError(statement.File, memory.Line, memory.Column, "Form 3 is not legal for this opcode.");
                return false;
            }

            form = memory.Kind switch
            {
                D64MemoryKind.Register => 0,
                D64MemoryKind.Displacement => 1,
                D64MemoryKind.Indexed => 3,
                _ => 2,
            };
            return true;
        }

        private bool RejectIllegalForm3(D64Statement statement, D64InstructionDefinition definition)
        {
            if (definition.IsLegalForm(3))
            {
                return true;
            }

            foreach (D64Operand operand in statement.Operands)
            {
                if (operand is D64MemoryOperand { Kind: D64MemoryKind.Indexed } memory)
                {
                    AddError(statement.File, memory.Line, memory.Column, "Form 3 is not legal for this opcode.");
                    return false;
                }
            }

            return true;
        }

        private bool TrySelectRegisterForm(D64Statement statement, D64InstructionDefinition definition, out byte form)
        {
            form = 0;
            string mnemonic = definition.Mnemonic;
            if (mnemonic is "MOV" or "ADD" or "SUB" or "AND" or "OR" or "XOR" or "CMP")
            {
                return RequireRegisters(statement, 2);
            }

            if (mnemonic is "MOVI32" or "MOVI64" or "ADDI" or "SUBI" or "ANDI" or "ORI" or "XORI" or "CMPI")
            {
                if (statement.Operands.Count != 2 || statement.Operands[0] is not D64RegisterOperand || statement.Operands[1] is not D64ImmediateOperand)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected a register and an immediate operand.");
                    return false;
                }

                form = 1;
                return true;
            }

            if (mnemonic is "PUSH" or "POP" or "ENTERG" or "INVTC")
            {
                return RequireRegisters(statement, 1);
            }

            if (mnemonic == "RDSYS")
            {
                if (statement.Operands.Count != 2 || statement.Operands[0] is not D64RegisterOperand || statement.Operands[1] is not D64SystemRegisterOperand)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected RDSYS Rd, sysreg.");
                    return false;
                }

                return true;
            }

            if (mnemonic == "WRSYS")
            {
                if (statement.Operands.Count != 2 || statement.Operands[0] is not D64SystemRegisterOperand || statement.Operands[1] is not D64RegisterOperand)
                {
                    AddError(statement.File, statement.Line, statement.Column, "Expected WRSYS sysreg, Rs.");
                    return false;
                }

                return true;
            }

            AddError(statement.File, statement.Line, statement.Column, $"Unsupported instruction '{mnemonic}'.");
            return false;
        }

        private bool RequireRegisters(D64Statement statement, int count)
        {
            if (statement.Operands.Count != count)
            {
                AddError(statement.File, statement.Line, statement.Column, "Unexpected operand count.");
                return false;
            }

            foreach (D64Operand operand in statement.Operands)
            {
                if (operand is not D64RegisterOperand)
                {
                    AddError(statement.File, operand.Line, operand.Column, "Expected a register operand.");
                    return false;
                }
            }

            return true;
        }

        private void EncodeInstruction(
            D64Statement statement,
            D64InstructionDefinition definition,
            byte form,
            ulong lineAddress,
            int length)
        {
            string mnemonic = definition.Mnemonic;
            byte opcode = definition.Opcode;
            if (IsImplied(mnemonic))
            {
                WriteInstruction(statement, opcode, 0, 0, 0, null, 0);
                return;
            }

            if (IsBranch(mnemonic))
            {
                EncodeBranch(statement, opcode, form, lineAddress, length);
                return;
            }

            if (mnemonic is "JMP" or "CALL")
            {
                EncodeJump(statement, opcode, form, lineAddress, length);
                return;
            }

            if (IsMemory(mnemonic) || mnemonic == "LEA")
            {
                EncodeMemoryInstruction(statement, opcode, form, lineAddress, length, mnemonic == "LEA");
                return;
            }

            if (mnemonic is "MOVE" or "FILL")
            {
                EncodeBlock(statement, opcode, mnemonic);
                return;
            }

            EncodeRegisterInstruction(statement, definition, lineAddress, length);
        }

        private void EncodeBranch(D64Statement statement, byte opcode, byte form, ulong lineAddress, int length)
        {
            D64ExpressionOperand expression = (D64ExpressionOperand)statement.Operands[0];
            if (!TryEvaluate(expression.Expression, statement, lineAddress, firstPassOnly: false, out Int128 target))
            {
                location += (ulong)length;
                return;
            }

            if ((target & 1) != 0)
            {
                AddError(statement.File, expression.Line, expression.Column, "Branch target must be even.");
                location += (ulong)length;
                return;
            }

            if (form == 2)
            {
                if (!TryAbsolute(statement, expression, target, out ulong address))
                {
                    location += (ulong)length;
                    return;
                }

                WriteInstruction(statement, opcode, 2, 0, 0, address, 8);
                return;
            }

            Int128 displacement = target - (Int128)(lineAddress + (ulong)length);
            if (!FitsSigned32(displacement))
            {
                AddError(statement.File, expression.Line, expression.Column, "Branch displacement is out of range.");
                location += (ulong)length;
                return;
            }

            if ((displacement & 1) != 0)
            {
                AddError(statement.File, expression.Line, expression.Column, "Branch displacement must be even.");
                location += (ulong)length;
                return;
            }

            WriteInstruction(statement, opcode, 1, 0, 0, (ulong)(uint)(int)displacement, 4);
        }

        private void EncodeJump(D64Statement statement, byte opcode, byte form, ulong lineAddress, int length)
        {
            if (statement.Operands[0] is D64MemoryOperand memory)
            {
                EncodeMemoryAddress(statement, opcode, form, 0, memory, lineAddress, length, absoluteForm: true);
                return;
            }

            if (form == 0)
            {
                byte rs = ((D64RegisterOperand)statement.Operands[0]).Register;
                WriteInstruction(statement, opcode, 0, 0, rs, null, 0);
                return;
            }

            D64ExpressionOperand expression = (D64ExpressionOperand)statement.Operands[0];
            if (!TryEvaluate(expression.Expression, statement, lineAddress, firstPassOnly: false, out Int128 target)
                || !TryAbsolute(statement, expression, target, out ulong address))
            {
                location += (ulong)length;
                return;
            }

            if ((address & 1) != 0)
            {
                AddError(statement.File, expression.Line, expression.Column, "Jump or call target must be even.");
                location += (ulong)length;
                return;
            }

            WriteInstruction(statement, opcode, 2, 0, 0, address, 8);
        }

        private void EncodeMemoryInstruction(
            D64Statement statement,
            byte opcode,
            byte form,
            ulong lineAddress,
            int length,
            bool lea)
        {
            byte rd = ((D64RegisterOperand)statement.Operands[0]).Register;
            if (lea && statement.Operands[1] is D64ExpressionOperand expression)
            {
                if (!TryEvaluate(expression.Expression, statement, lineAddress, firstPassOnly: false, out Int128 target))
                {
                    location += (ulong)length;
                    return;
                }

                Int128 displacement = target - (Int128)(lineAddress + (ulong)length);
                if (!FitsSigned64(displacement))
                {
                    AddError(statement.File, expression.Line, expression.Column, "LEA displacement is out of range.");
                    location += (ulong)length;
                    return;
                }

                WriteInstruction(statement, opcode, 2, rd, 0, ToUInt64(displacement), 8);
                return;
            }

            D64MemoryOperand memory = (D64MemoryOperand)statement.Operands[1];
            if (lea && memory.Kind == D64MemoryKind.PcRelative)
            {
                if (!TryEvaluate(memory.Displacement!, statement, lineAddress, firstPassOnly: false, out Int128 pcDisplacement))
                {
                    location += (ulong)length;
                    return;
                }

                if (!FitsSigned64(pcDisplacement))
                {
                    AddError(statement.File, memory.Line, memory.Column, "LEA displacement is out of range.");
                    location += (ulong)length;
                    return;
                }

                WriteInstruction(statement, opcode, 2, rd, 0, ToUInt64(pcDisplacement), 8);
                return;
            }

            EncodeMemoryAddress(statement, opcode, form, rd, memory, lineAddress, length, absoluteForm: !lea);
        }

        private void EncodeMemoryAddress(
            D64Statement statement,
            byte opcode,
            byte form,
            byte rd,
            D64MemoryOperand memory,
            ulong lineAddress,
            int length,
            bool absoluteForm)
        {
            if (form == 0)
            {
                WriteInstruction(statement, opcode, 0, rd, memory.BaseRegister, null, 0);
                return;
            }

            if (form == 3)
            {
                EncodeIndexed(statement, opcode, rd, memory, lineAddress, length);
                return;
            }

            if (!TryEvaluate(memory.Displacement!, statement, lineAddress, firstPassOnly: false, out Int128 value))
            {
                location += (ulong)length;
                return;
            }

            if (form == 1)
            {
                if (!FitsSigned32(value))
                {
                    AddError(statement.File, memory.Line, memory.Column, "Memory displacement is out of range.");
                    location += (ulong)length;
                    return;
                }

                WriteInstruction(statement, opcode, 1, rd, memory.BaseRegister, (ulong)(uint)(int)value, 4);
                return;
            }

            if (!absoluteForm || !TryAbsolute(statement, memory, value, out ulong address))
            {
                location += (ulong)length;
                return;
            }

            WriteInstruction(statement, opcode, 2, rd, 0, address, 8);
        }

        private void EncodeIndexed(
            D64Statement statement,
            byte opcode,
            byte rd,
            D64MemoryOperand memory,
            ulong lineAddress,
            int length)
        {
            Int128 scale = 1;
            if (memory.Scale is not null
                && !TryEvaluate(memory.Scale, statement, lineAddress, firstPassOnly: false, out scale))
            {
                location += (ulong)length;
                return;
            }

            if (!TryScaleLog2(scale, out byte scaleLog2))
            {
                AddError(statement.File, memory.Scale?.Line ?? memory.Line, memory.Scale?.Column ?? memory.Column, "Index scale must be 1, 2, 4 or 8.");
                location += (ulong)length;
                return;
            }

            Int128 displacement = 0;
            if (memory.Displacement is not null
                && !TryEvaluate(memory.Displacement, statement, lineAddress, firstPassOnly: false, out displacement))
            {
                location += (ulong)length;
                return;
            }

            if (!FitsSigned32(displacement))
            {
                AddError(statement.File, memory.Line, memory.Column, "Memory displacement is out of range.");
                location += (ulong)length;
                return;
            }

            EmitInstruction(
                statement,
                opcode,
                3,
                rd,
                memory.BaseRegister,
                () => D64Encoder.WriteIndexedPayload(payload, memory.IndexRegister, scaleLog2, (int)displacement),
                6);
        }

        private void EncodeBlock(D64Statement statement, byte opcode, string mnemonic)
        {
            byte rd;
            byte rs;
            byte rc;
            if (mnemonic == "MOVE")
            {
                rd = ((D64MemoryOperand)statement.Operands[0]).BaseRegister;
                rs = ((D64MemoryOperand)statement.Operands[1]).BaseRegister;
                rc = ((D64RegisterOperand)statement.Operands[2]).Register;
            }
            else
            {
                rd = ((D64MemoryOperand)statement.Operands[0]).BaseRegister;
                rs = ((D64RegisterOperand)statement.Operands[1]).Register;
                rc = ((D64RegisterOperand)statement.Operands[2]).Register;
            }

            WriteInstruction(statement, opcode, 1, rd, rs, rc, 4);
        }

        private void EncodeRegisterInstruction(D64Statement statement, D64InstructionDefinition definition, ulong lineAddress, int length)
        {
            string mnemonic = definition.Mnemonic;
            byte opcode = definition.Opcode;
            if (mnemonic is "MOV" or "ADD" or "SUB" or "AND" or "OR" or "XOR" or "CMP")
            {
                byte rd = ((D64RegisterOperand)statement.Operands[0]).Register;
                byte rs = ((D64RegisterOperand)statement.Operands[1]).Register;
                WriteInstruction(statement, opcode, 0, rd, rs, null, 0);
                return;
            }

            if (mnemonic is "MOVI32" or "MOVI64" or "ADDI" or "SUBI" or "ANDI" or "ORI" or "XORI" or "CMPI")
            {
                byte rd = ((D64RegisterOperand)statement.Operands[0]).Register;
                D64ImmediateOperand immediate = (D64ImmediateOperand)statement.Operands[1];
                if (!TryEvaluate(immediate.Expression, statement, lineAddress, firstPassOnly: false, out Int128 value))
                {
                    location += (ulong)length;
                    return;
                }

                if (mnemonic == "MOVI32")
                {
                    if (value < 0 || value > uint.MaxValue)
                    {
                        AddError(statement.File, immediate.Line, immediate.Column, "MOVI32 immediate is out of range.");
                        location += (ulong)length;
                        return;
                    }

                    WriteInstruction(statement, opcode, 1, rd, 0, (ulong)value, 4);
                    return;
                }

                if (mnemonic == "MOVI64")
                {
                    if (value < long.MinValue || value > ulong.MaxValue)
                    {
                        AddError(statement.File, immediate.Line, immediate.Column, "MOVI64 immediate is out of range.");
                        location += (ulong)length;
                        return;
                    }

                    WriteInstruction(statement, opcode, 1, rd, 0, ToUInt64(value), 8);
                    return;
                }

                if (!FitsSigned32(value))
                {
                    AddError(statement.File, immediate.Line, immediate.Column, "ALU immediate is out of range.");
                    location += (ulong)length;
                    return;
                }

                WriteInstruction(statement, opcode, 1, rd, 0, (ulong)(uint)(int)value, 4);
                return;
            }

            if (mnemonic is "PUSH" or "ENTERG" or "INVTC")
            {
                WriteInstruction(statement, opcode, 0, 0, ((D64RegisterOperand)statement.Operands[0]).Register, null, 0);
                return;
            }

            if (mnemonic == "POP")
            {
                WriteInstruction(statement, opcode, 0, ((D64RegisterOperand)statement.Operands[0]).Register, 0, null, 0);
                return;
            }

            if (mnemonic == "RDSYS")
            {
                byte rd = ((D64RegisterOperand)statement.Operands[0]).Register;
                byte sys = ((D64SystemRegisterOperand)statement.Operands[1]).Id;
                WriteInstruction(statement, opcode, 0, rd, sys, null, 0);
                return;
            }

            if (mnemonic == "WRSYS")
            {
                byte sys = ((D64SystemRegisterOperand)statement.Operands[0]).Id;
                byte rs = ((D64RegisterOperand)statement.Operands[1]).Register;
                WriteInstruction(statement, opcode, 0, sys, rs, null, 0);
            }
        }

        private void WriteInstruction(D64Statement statement, byte opcode, byte form, byte rd, byte rs, ulong? payloadValue, int payloadWidth)
        {
            EmitInstruction(
                statement,
                opcode,
                form,
                rd,
                rs,
                payloadValue is ulong value ? () => D64Encoder.WritePayload(payload, value, payloadWidth) : null,
                payloadWidth);
        }

        private void EmitInstruction(
            D64Statement statement,
            byte opcode,
            byte form,
            byte rd,
            byte rs,
            Action? writePayload,
            int payloadWidth)
        {
            int length = 2 + payloadWidth;
            if (!CanEmit(statement, length))
            {
                location += (ulong)length;
                return;
            }

            D64Encoder.WriteUnit(payload, opcode, form, rd, rs);
            writePayload?.Invoke();
            location += (ulong)length;
        }

        private bool TryAbsolute(D64Statement statement, D64Operand operand, Int128 value, out ulong address)
        {
            if (value < long.MinValue || value > ulong.MaxValue)
            {
                AddError(statement.File, operand.Line, operand.Column, "Absolute address is out of range.");
                address = 0;
                return false;
            }

            address = ToUInt64(value);
            return true;
        }

        private bool TryEvaluate(
            D64Expression expression,
            D64Statement statement,
            ulong lineAddress,
            bool firstPassOnly,
            out Int128 value)
        {
            try
            {
                value = Evaluate(expression, statement, lineAddress, firstPassOnly, []);
                return true;
            }
            catch (EvalException ex)
            {
                AddError(statement.File, ex.Line, ex.Column, ex.Message);
                value = 0;
                return false;
            }
        }

        private Int128 Evaluate(
            D64Expression expression,
            D64Statement statement,
            ulong lineAddress,
            bool firstPassOnly,
            HashSet<string> resolving)
        {
            switch (expression)
            {
                case D64LiteralExpression literal:
                    return literal.Value;
                case D64CurrentAddressExpression:
                    return lineAddress;
                case D64SymbolExpression symbol:
                    return EvaluateSymbol(symbol, statement, lineAddress, firstPassOnly, resolving);
                case D64UnaryExpression unary:
                    return EvaluateUnary(unary, statement, lineAddress, firstPassOnly, resolving);
                case D64BinaryExpression binary:
                    return EvaluateBinary(binary, statement, lineAddress, firstPassOnly, resolving);
                default:
                    throw new EvalException(expression.Line, expression.Column, "Invalid expression.");
            }
        }

        private Int128 EvaluateSymbol(
            D64SymbolExpression symbol,
            D64Statement statement,
            ulong lineAddress,
            bool firstPassOnly,
            HashSet<string> resolving)
        {
            string key;
            if (symbol.LocalNumber != 0)
            {
                if (currentGlobal is null)
                {
                    throw new EvalException(symbol.Line, symbol.Column, "A local label requires a preceding global label.");
                }

                key = LocalKey(currentGlobal, symbol.LocalNumber);
            }
            else
            {
                key = symbol.Name;
            }

            if (!symbols.TryGetValue(key, out SymbolEntry? entry))
            {
                throw new EvalException(symbol.Line, symbol.Column, $"Undefined symbol '{symbol.Name}'.");
            }

            if (entry.Value is Int128 known)
            {
                return known;
            }

            if (entry.Expression is null)
            {
                throw new EvalException(symbol.Line, symbol.Column, $"Undefined symbol '{symbol.Name}'.");
            }

            if (!resolving.Add(key))
            {
                throw new EvalException(symbol.Line, symbol.Column, "Constant cycle detected.");
            }

            string? savedGlobal = currentGlobal;
            currentGlobal = entry.DefinitionScope;
            Int128 resolved = Evaluate(entry.Expression, statement, entry.DefinitionAddress, firstPassOnly: false, resolving);
            currentGlobal = savedGlobal;
            resolving.Remove(key);
            entry.Value = resolved;
            return resolved;
        }

        private Int128 EvaluateUnary(
            D64UnaryExpression unary,
            D64Statement statement,
            ulong lineAddress,
            bool firstPassOnly,
            HashSet<string> resolving)
        {
            Int128 operand = Evaluate(unary.Operand, statement, lineAddress, firstPassOnly, resolving);
            try
            {
                return unary.Operator switch
                {
                    D64UnaryOperator.Plus => operand,
                    D64UnaryOperator.Minus => checked(-operand),
                    D64UnaryOperator.LowByte => operand & 0xFF,
                    D64UnaryOperator.HighByte => (operand >> 8) & 0xFF,
                    _ => operand,
                };
            }
            catch (OverflowException)
            {
                throw new EvalException(unary.Line, unary.Column, "Arithmetic overflow.");
            }
        }

        private Int128 EvaluateBinary(
            D64BinaryExpression binary,
            D64Statement statement,
            ulong lineAddress,
            bool firstPassOnly,
            HashSet<string> resolving)
        {
            Int128 left = Evaluate(binary.Left, statement, lineAddress, firstPassOnly, resolving);
            Int128 right = Evaluate(binary.Right, statement, lineAddress, firstPassOnly, resolving);
            try
            {
                return binary.Operator switch
                {
                    D64BinaryOperator.Multiply => checked(left * right),
                    D64BinaryOperator.Divide => right == 0
                        ? throw new EvalException(binary.Line, binary.Column, "Division by zero.")
                        : left / right,
                    D64BinaryOperator.Add => checked(left + right),
                    D64BinaryOperator.Subtract => checked(left - right),
                    D64BinaryOperator.And => left & right,
                    D64BinaryOperator.Xor => left ^ right,
                    D64BinaryOperator.Or => left | right,
                    _ => left,
                };
            }
            catch (OverflowException)
            {
                throw new EvalException(binary.Line, binary.Column, "Arithmetic overflow.");
            }
        }

        private void ResolveConstant(string name, D64Statement statement)
        {
            if (!symbols.TryGetValue(name, out SymbolEntry? entry) || entry.Value is not null || entry.Expression is null)
            {
                return;
            }

            if (TryEvaluate(entry.Expression, statement, location, firstPassOnly: false, out Int128 value))
            {
                entry.Value = value;
            }
        }

        private void ResolveRemainingConstants()
        {
            foreach (KeyValuePair<string, SymbolEntry> pair in symbols)
            {
                if (pair.Value.Kind != D64SymbolKind.Constant || pair.Value.Value is not null || pair.Value.Expression is null)
                {
                    continue;
                }

                D64Statement dummy = new(DisplayPath(rootPath), 1, 1);
                if (TryEvaluate(pair.Value.Expression, dummy, location, firstPassOnly: false, out Int128 value))
                {
                    pair.Value.Value = value;
                }
            }
        }

        private bool TryEmitByte(D64Statement statement, byte value)
        {
            if (!CanEmit(statement, 1))
            {
                return false;
            }

            payload.Add(value);
            location++;
            return true;
        }

        private bool CanEmit(D64Statement statement, int count)
        {
            if (location < DefaultOrigin || location + (ulong)count - 1 > MaxAddress || payload.Count + count > MaxPayloadLength)
            {
                AddError(statement.File, statement.Line, statement.Column, "Emitted bytes must lie in 0x1000-0x7FFFF.");
                return false;
            }

            ulong expected = DefaultOrigin + (ulong)payload.Count;
            if (location != expected)
            {
                AddError(statement.File, statement.Line, statement.Column, "Internal location mismatch.");
                return false;
            }

            return true;
        }

        private void AddError(string file, int line, int column, string message)
        {
            diagnostics.Add(new D64Diagnostic(file, line, column, message));
            passFailed = true;
        }

        private D64AssemblyResult Fail()
        {
            _ = passFailed;
            return new D64AssemblyResult(false, [], [], diagnostics);
        }

        private string DisplayPath(string path)
        {
            if (string.Equals(path, rootPath, StringComparison.Ordinal))
            {
                return rootPath.Replace('\\', '/');
            }

            string fullRoot = Path.GetFullPath(rootDirectory);
            string fullPath = Path.IsPathRooted(path) ? Path.GetFullPath(path) : Path.GetFullPath(path);
            string relative = Path.GetRelativePath(fullRoot, fullPath);
            return relative.Replace('\\', '/');
        }

        private string ContainingDirectory(string displayFile)
        {
            if (string.Equals(displayFile, rootPath.Replace('\\', '/'), StringComparison.Ordinal) || string.Equals(displayFile, rootPath, StringComparison.Ordinal))
            {
                return rootDirectory;
            }

            string combined = Path.Join(rootDirectory, displayFile.Replace('/', Path.DirectorySeparatorChar));
            string? directory = Path.GetDirectoryName(combined);
            return string.IsNullOrEmpty(directory) ? rootDirectory : directory;
        }
    }

    private sealed class SymbolEntry
    {
        public SymbolEntry(
            string outputName,
            D64SymbolKind kind,
            Int128? value,
            D64Expression? expression,
            ulong definitionAddress = 0,
            string? definitionScope = null)
        {
            OutputName = outputName;
            Kind = kind;
            Value = value;
            Expression = expression;
            DefinitionAddress = definitionAddress;
            DefinitionScope = definitionScope;
        }

        public string OutputName { get; }

        public D64SymbolKind Kind { get; }

        public Int128? Value { get; set; }

        public D64Expression? Expression { get; }

        public ulong DefinitionAddress { get; }

        public string? DefinitionScope { get; }
    }

    private sealed class EvalException : Exception
    {
        public EvalException(int line, int column, string message)
            : base(message)
        {
            Line = line;
            Column = column;
        }

        public int Line { get; }

        public int Column { get; }
    }
}