// This file is share with DFrame.Controller and DFrame.
// Original exists in DFrame.Controller.

// DFrame.Worker does not use implicit using so keep all using.
using MagicOnion;
using MessagePack;
using SerializerFoundation;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnitGenerator;
#if DFRAME_CONTROLLER
using DFrame;
using DFrame.Controller;
#endif

#if DFRAME_CONTROLLER
namespace DFrame.Controller
{
    [UnitOf(typeof(Guid), GenerateOptions.GuidJson)]
    public readonly partial struct ExecutionId { }

    [UnitOf(typeof(Guid), GenerateOptions.GuidJson)]
    public readonly partial struct WorkerId { }

    [UnitOf(typeof(Guid), GenerateOptions.GuidJson)]
    public readonly partial struct WorkloadId { }
}
#endif

namespace DFrame
{
    public interface IControllerHub : IStreamingHub<IControllerHub, IWorkerReceiver>
    {
        Task ConnectAsync(WorkloadInfo[] workloads, Dictionary<string, string> metadata);
        Task CreateWorkloadCompleteAsync(ExecutionId executionId);
        Task ReportProgressAsync(ExecuteResult result);
        Task ReportProgressBatchedAsync(BatchedExecuteResult result);
        Task ExecuteCompleteAsync(Dictionary<WorkloadId, Dictionary<string, string>?> results);
        Task TeardownCompleteAsync();
    }

    public interface IWorkerReceiver
    {
        void CreateWorkloadAndSetup(CommandMode commandMode, ExecutionId executionId, int createCount, int concurrency, long totalRequestCount, string workloadName, KeyValuePair<string, string>[] parameters);
        void Execute(long[] executeCount); // exec count per workload
        void Stop();
        void Teardown();
    }

    internal static class GenerateOptions
    {
        internal const UnitGenerateOptions Guid = UnitGenerateOptions.MessagePackFormatter | UnitGenerateOptions.ParseMethod | UnitGenerateOptions.Comparable | UnitGenerateOptions.WithoutComparisonOperator;
        internal const UnitGenerateOptions GuidJson = UnitGenerateOptions.MessagePackFormatter | UnitGenerateOptions.ParseMethod | UnitGenerateOptions.Comparable | UnitGenerateOptions.WithoutComparisonOperator | UnitGenerateOptions.JsonConverter | UnitGenerateOptions.JsonConverterDictionaryKeySupport;
    }

#if !DFRAME_CONTROLLER

    [UnitOf(typeof(Guid), GenerateOptions.Guid)]
    public readonly partial struct ExecutionId { }

    [UnitOf(typeof(Guid), GenerateOptions.Guid)]
    public readonly partial struct WorkerId { }

    [UnitOf(typeof(Guid), GenerateOptions.Guid)]
    public readonly partial struct WorkloadId { }
#endif

    [MessagePackObject]
    public class ExecuteResult
    {
        [Key(0)]
        public WorkloadId WorkloadId { get; }
        [Key(1)]
        public TimeSpan Elapsed { get; }
        [Key(2)]
        public long ExecutionNo { get; }
        [Key(3)]
        public bool HasError { get; }
        [Key(4)]
        public string? ErrorMessage { get; }

        public ExecuteResult(WorkloadId workloadId, TimeSpan elapsed, long executionNo, bool hasError, string? errorMessage)
        {
            WorkloadId = workloadId;
            Elapsed = elapsed;
            ExecutionNo = executionNo;
            HasError = hasError;
            ErrorMessage = errorMessage;
        }
    }

    [MessagePackObject]
    public class BatchedExecuteResult
    {
        [Key(0)]
        public WorkloadId WorkloadId { get; }

        [Key(1)]
        public BatchList BatchedElapsed { get; }

        public BatchedExecuteResult(WorkloadId workloadId, BatchList batchedElapsed)
        {
            WorkloadId = workloadId;
            BatchedElapsed = batchedElapsed;
        }
    }

    [MessagePackFormatter(typeof(BatchListFormatter<,>))]
    public sealed class BatchList
    {
        long[]? forWrite;
        ReadOnlyMemory<byte>? forRead;
        int count;

        public BatchList(int capacity)
        {
            this.forWrite = new long[capacity];
            this.count = 0;
        }

        internal BatchList(ReadOnlyMemory<byte> data, int count)
        {
            this.forRead = data;
            this.count = count;
        }

        public ReadOnlySpan<long> AsSpan()
        {
            if (forRead != null)
            {
                return MemoryMarshal.Cast<byte, long>(forRead.Value.Span);
            }
            if (forWrite != null)
            {
                return forWrite.AsSpan(0, count);
            }
            return Array.Empty<long>();
        }

        public int Count => count;

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public void Add(long value)
        {
            forWrite![count++] = value;
        }

        public void Clear()
        {
            this.count = 0;
        }
    }

    // BatchList is bin of raw(little-endian) long[].
    internal sealed partial class BatchListFormatter<TWriteBuffer, TReadBuffer> : IMessagePackFormatter<TWriteBuffer, TReadBuffer, BatchList>
    {
        public void Initialize(MessagePackFormatterResolver resolver)
        {
        }

        public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, BatchList value)
        {
            buffer.WriteBinary(MemoryMarshal.Cast<long, byte>(value.AsSpan()));
        }

        public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref BatchList value)
        {
            if (buffer.TryReadNil())
            {
                value = new BatchList(0);
                return;
            }

            // allocates new array, the source buffer can not be referenced after deserialize.
            var bytes = buffer.ReadBinary();
            value = new BatchList(bytes, bytes.Length / sizeof(long));
        }
    }

    [MessagePackObject]
    public class WorkloadInfo
    {
        [Key(0)]
        public string Name { get; }

        // Selections => Enum Names or True/False for boolean
        [Key(1)]
        public WorkloadParameterInfo[] Arguments { get; }

        public WorkloadInfo(string name, WorkloadParameterInfo[] arguments)
        {
            Name = name;
            Arguments = arguments;
        }
    }

    [MessagePackObject]
    public class WorkloadParameterInfo
    {
        public WorkloadParameterInfo(AllowParameterType parameterType, bool isNullable, bool isArray, object? defaultValue, string parameterName, string[] enumNames, string? enumTypeName)
        {
            ParameterType = parameterType;
            IsNullable = isNullable;
            IsArray = isArray;
            DefaultValue = defaultValue;
            ParameterName = parameterName;
            EnumNames = enumNames;
            EnumTypeName = enumTypeName;
        }

        [Key(0)]
        public AllowParameterType ParameterType { get; }
        [Key(1)]
        public bool IsNullable { get; }
        [Key(2)]
        public bool IsArray { get; }
        [Key(3)]
        public object? DefaultValue { get; }
        [Key(4)]
        public string ParameterName { get; }
        [Key(5)]
        public string[] EnumNames { get; }
        [Key(6)]
        public string? EnumTypeName { get; }

        public string GetTypeLabel()
        {
            var typeName = (EnumTypeName != null) ? EnumTypeName : ParameterType.ToString();

            if (!IsArray && !IsNullable) return typeName;
            if (IsArray && !IsNullable) return $"{typeName}[]";
            if (IsArray && IsNullable) return $"{typeName}[]?";
            if (IsNullable) return $"{typeName}?";
            return typeName.ToString();
        }
    }

    public enum AllowParameterType
    {
        // Primitives + Guid + DateTime + Enum
        Enum,
        Guid,
        Boolean,
        Char,
        SByte,
        Byte,
        Int16,
        UInt16,
        Int32,
        UInt32,
        Int64,
        UInt64,
        Single,
        Double,
        Decimal,
        DateTime,
        String,
    }

    public enum CommandMode
    {
        Request,
        Repeat,
        Duration,
        InfiniteLoop
    }
}
