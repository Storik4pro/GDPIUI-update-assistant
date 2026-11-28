using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using UpdateHelperFromGDPIUI.Models;

namespace UpdateHelperFromGDPIUI.Services
{
    internal sealed class MigrationHandoffSession : IDisposable
    {
        private const int ProtocolVersion = 1;
        private const string ArgumentPrefix = "--gdpiui-migration=";
        private const string PipePrefix = "GDPIUI-Updater-";
        private const int MaximumStatusBytes = 64 * 1024;
        private static readonly TimeSpan ActivationRetryInterval = TimeSpan.FromMilliseconds(900);
        private static readonly TimeSpan ReceiverContactTimeout = TimeSpan.FromSeconds(60);

        private readonly ArchiveCreationResult archive;
        private readonly string sessionToken;
        private readonly CancellationTokenSource lifetimeCancellation = new CancellationTokenSource();
        private readonly TaskCompletionSource<bool> receiverContact =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> archiveTransfer =
            new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<MigrationHandoffResult> completion =
            new TaskCompletionSource<MigrationHandoffResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly object syncRoot = new object();
        private CancellationTokenRegistration externalCancellationRegistration;
        private IProgress<MigrationHandoffProgress> progress;
        private bool started;
        private bool disposed;

        private MigrationHandoffSession(
            ArchiveCreationResult archiveResult,
            string pipeName,
            string token,
            string activationArgument)
        {
            archive = archiveResult;
            PipeName = pipeName;
            sessionToken = token;
            ActivationArgument = activationArgument;
        }

        public string PipeName { get; private set; }

        public string ActivationArgument { get; private set; }

        public static MigrationHandoffSession Create(ArchiveCreationResult archiveResult)
        {
            ValidateArchive(archiveResult);
            string pipeName = PipePrefix + archiveResult.MigrationId.ToString("N") + "-" +
                CreateRandomBase64Url(12);
            string token = CreateRandomBase64Url(32);
            string argument = CreateActivationArgument(archiveResult, pipeName, token);
            return new MigrationHandoffSession(archiveResult, pipeName, token, argument);
        }

        public void Start(
            IProgress<MigrationHandoffProgress> handoffProgress,
            CancellationToken cancellationToken)
        {
            lock (syncRoot)
            {
                ThrowIfDisposed();
                if (started)
                {
                    throw new InvalidOperationException("The migration handoff listener is already running.");
                }
                started = true;
                progress = handoffProgress;
                externalCancellationRegistration = cancellationToken.Register(
                    () => lifetimeCancellation.Cancel());
                _ = ListenAsync(lifetimeCancellation.Token);
            }
        }

        public async Task<MigrationHandoffResult> WaitForCompletionAsync(
            Func<Task> reactivateAsync,
            CancellationToken cancellationToken)
        {
            if (reactivateAsync == null)
            {
                throw new ArgumentNullException("reactivateAsync");
            }
            lock (syncRoot)
            {
                ThrowIfDisposed();
                if (!started)
                {
                    throw new InvalidOperationException("The migration handoff listener was not started.");
                }
            }

            DateTimeOffset contactDeadline = DateTimeOffset.UtcNow.Add(ReceiverContactTimeout);
            Exception lastActivationError = null;
            while (!receiverContact.Task.IsCompleted && !completion.Task.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Task delay = Task.Delay(ActivationRetryInterval, cancellationToken);
                Task winner = await Task.WhenAny(receiverContact.Task, completion.Task, delay)
                    .ConfigureAwait(false);
                if (winner != delay)
                {
                    break;
                }
                if (DateTimeOffset.UtcNow >= contactDeadline)
                {
                    throw new TimeoutException(
                        "CDPIUI did not acknowledge the migration activation within 60 seconds.",
                        lastActivationError);
                }
                try
                {
                    await reactivateAsync().ConfigureAwait(false);
                    lastActivationError = null;
                }
                catch (Exception exception)
                {
                    lastActivationError = exception;
                }
            }

            return await AwaitWithCancellation(completion.Task, cancellationToken).ConfigureAwait(false);
        }

        public async Task<bool> WaitForArchiveTransferAsync(
            Func<Task> reactivateAsync,
            CancellationToken cancellationToken)
        {
            if (reactivateAsync == null)
            {
                throw new ArgumentNullException("reactivateAsync");
            }
            lock (syncRoot)
            {
                ThrowIfDisposed();
                if (!started)
                {
                    throw new InvalidOperationException("The migration handoff listener was not started.");
                }
            }

            DateTimeOffset deadline = DateTimeOffset.UtcNow.Add(ReceiverContactTimeout);
            Exception lastActivationError = null;
            while (!archiveTransfer.Task.IsCompleted)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Task delay = Task.Delay(ActivationRetryInterval, cancellationToken);
                Task winner = await Task.WhenAny(archiveTransfer.Task, delay).ConfigureAwait(false);
                if (winner == archiveTransfer.Task)
                {
                    break;
                }
                if (DateTimeOffset.UtcNow >= deadline)
                {
                    throw new TimeoutException(
                        "CDPIUI did not stage the migration archive within 60 seconds.",
                        lastActivationError);
                }
                if (!receiverContact.Task.IsCompleted)
                {
                    try
                    {
                        await reactivateAsync().ConfigureAwait(false);
                        lastActivationError = null;
                    }
                    catch (Exception exception)
                    {
                        lastActivationError = exception;
                    }
                }
            }

            return await AwaitWithCancellation(archiveTransfer.Task, cancellationToken)
                .ConfigureAwait(false);
        }

        private async Task ListenAsync(CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested && !completion.Task.IsCompleted)
                {
                    using (NamedPipeServerStream pipe = CreatePipeServer())
                    {
                        await pipe.WaitForConnectionAsync(cancellationToken).ConfigureAwait(false);
                        string json;
                        try
                        {
                            json = await ReadStatusLineAsync(
                                pipe, cancellationToken).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (IOException)
                        {
                            continue;
                        }
                        catch (InvalidDataException)
                        {
                            continue;
                        }
                        catch (DecoderFallbackException)
                        {
                            continue;
                        }
                        MigrationHandoffProgress status;
                        if (!TryParseStatus(json, out status))
                        {
                            continue;
                        }

                        receiverContact.TrySetResult(true);
                        progress?.Report(status);
                        if ((int)status.State >= (int)MigrationHandoffState.ReadyForComponents &&
                            status.State != MigrationHandoffState.Failed)
                        {
                            archiveTransfer.TrySetResult(true);
                        }
                        else if (status.State == MigrationHandoffState.Failed)
                        {
                            archiveTransfer.TrySetResult(false);
                        }
                        if (status.State == MigrationHandoffState.Completed)
                        {
                            completion.TrySetResult(new MigrationHandoffResult
                            {
                                MigrationId = archive.MigrationId,
                                ArchiveSha256 = archive.MigrationArchiveSha256,
                                CompletedUtc = status.TimestampUtc
                            });
                        }
                        else if (status.State == MigrationHandoffState.Failed &&
                            IsFatalFailure(status.ErrorCode))
                        {
                            completion.TrySetException(new InvalidDataException(
                                BuildFailureMessage(status.Message, status.ErrorCode)));
                        }
                    }
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                IOException failure = new IOException(
                    "The migration status channel failed.", exception);
                archiveTransfer.TrySetException(failure);
                completion.TrySetException(failure);
            }
        }

        private NamedPipeServerStream CreatePipeServer()
        {
            SecurityIdentifier currentUser = WindowsIdentity.GetCurrent().User;
            if (currentUser == null)
            {
                throw new InvalidOperationException("The current Windows identity is unavailable.");
            }

            PipeSecurity security = new PipeSecurity();
            security.SetAccessRuleProtection(true, false);
            security.SetOwner(currentUser);
            security.AddAccessRule(new PipeAccessRule(
                currentUser,
                PipeAccessRights.ReadWrite,
                AccessControlType.Allow));
            security.AddAccessRule(new PipeAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                PipeAccessRights.FullControl,
                AccessControlType.Allow));

            return new NamedPipeServerStream(
                PipeName,
                PipeDirection.In,
                1,
                PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous,
                4096,
                4096,
                security);
        }

        private static async Task<string> ReadStatusLineAsync(
            Stream stream,
            CancellationToken cancellationToken)
        {
            byte[] buffer = new byte[1024];
            using (MemoryStream output = new MemoryStream())
            {
                while (output.Length <= MaximumStatusBytes)
                {
                    int read = await stream.ReadAsync(
                        buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                    if (read == 0)
                    {
                        break;
                    }
                    int newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
                    int count = newline >= 0 ? newline : read;
                    if (output.Length + count > MaximumStatusBytes)
                    {
                        throw new InvalidDataException("A migration status message is too large.");
                    }
                    output.Write(buffer, 0, count);
                    if (newline >= 0)
                    {
                        break;
                    }
                }

                byte[] bytes = output.ToArray();
                int length = bytes.Length;
                if (length > 0 && bytes[length - 1] == (byte)'\r')
                {
                    length--;
                }
                return new UTF8Encoding(false, true).GetString(bytes, 0, length);
            }
        }

        private bool TryParseStatus(string json, out MigrationHandoffProgress status)
        {
            status = null;
            if (string.IsNullOrWhiteSpace(json))
            {
                return false;
            }

            try
            {
                JavaScriptSerializer serializer = new JavaScriptSerializer
                {
                    MaxJsonLength = MaximumStatusBytes,
                    RecursionLimit = 16
                };
                IDictionary<string, object> data = serializer.DeserializeObject(json)
                    as IDictionary<string, object>;
                string[] expectedKeys =
                {
                    "protocolVersion", "migrationId", "sessionToken", "state", "progress",
                    "message", "errorCode", "timestampUtc"
                };
                if (data == null || data.Count != expectedKeys.Length ||
                    expectedKeys.Any(key => !data.ContainsKey(key)) ||
                    Convert.ToInt32(data["protocolVersion"], CultureInfo.InvariantCulture) != ProtocolVersion)
                {
                    return false;
                }

                Guid migrationId;
                MigrationHandoffState stateValue;
                DateTimeOffset timestamp;
                string migrationText = Convert.ToString(data["migrationId"], CultureInfo.InvariantCulture);
                string tokenText = Convert.ToString(data["sessionToken"], CultureInfo.InvariantCulture);
                string stateText = Convert.ToString(data["state"], CultureInfo.InvariantCulture);
                string timestampText = Convert.ToString(data["timestampUtc"], CultureInfo.InvariantCulture);
                if (!Guid.TryParseExact(migrationText, "D", out migrationId) ||
                    migrationId != archive.MigrationId ||
                    !FixedTimeEquals(tokenText, sessionToken) ||
                    !Enum.TryParse(stateText, false, out stateValue) ||
                    !DateTimeOffset.TryParseExact(
                        timestampText,
                        "O",
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.RoundtripKind,
                        out timestamp))
                {
                    return false;
                }

                double percentage = Convert.ToDouble(data["progress"], CultureInfo.InvariantCulture);
                string message = data["message"] == null
                    ? null
                    : Convert.ToString(data["message"], CultureInfo.InvariantCulture);
                string errorCode = data["errorCode"] == null
                    ? null
                    : Convert.ToString(data["errorCode"], CultureInfo.InvariantCulture);
                if (double.IsNaN(percentage) || double.IsInfinity(percentage) ||
                    percentage < 0 || percentage > 100 ||
                    (message != null && message.Length > 16384) ||
                    (errorCode != null && errorCode.Length > 256))
                {
                    return false;
                }

                status = new MigrationHandoffProgress
                {
                    State = stateValue,
                    Progress = percentage,
                    Message = message,
                    ErrorCode = errorCode,
                    TimestampUtc = timestamp
                };
                return true;
            }
            catch (ArgumentException)
            {
                return false;
            }
            catch (FormatException)
            {
                return false;
            }
            catch (InvalidCastException)
            {
                return false;
            }
            catch (OverflowException)
            {
                return false;
            }
        }

        private static bool IsFatalFailure(string errorCode)
        {
            return string.Equals(errorCode, "MIGRATION_ARCHIVE_NOT_FOUND", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_ARCHIVE_INVALID", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_ARCHIVE_ACCESS_DENIED", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_PREPARATION_FAILED", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_CANCELED", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_WINDOW_CLOSED", StringComparison.Ordinal) ||
                string.Equals(errorCode, "MIGRATION_BUSY", StringComparison.Ordinal);
        }

        private static string BuildFailureMessage(string message, string errorCode)
        {
            string detail = string.IsNullOrWhiteSpace(message)
                ? "CDPIUI rejected the migration package."
                : message;
            return string.IsNullOrWhiteSpace(errorCode)
                ? detail
                : detail + " (" + errorCode + ")";
        }

        private static async Task<T> AwaitWithCancellation<T>(
            Task<T> task,
            CancellationToken cancellationToken)
        {
            Task cancellation = Task.Delay(Timeout.Infinite, cancellationToken);
            Task winner = await Task.WhenAny(task, cancellation).ConfigureAwait(false);
            if (winner != task)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }
            return await task.ConfigureAwait(false);
        }

        private static string CreateActivationArgument(
            ArchiveCreationResult archiveResult,
            string pipeName,
            string token)
        {
            string value = string.Join(
                ".",
                ProtocolVersion.ToString(CultureInfo.InvariantCulture),
                EncodeBase64Url(Encoding.UTF8.GetBytes(
                    Path.GetFullPath(archiveResult.MigrationArchivePath))),
                archiveResult.MigrationArchiveSha256.ToLowerInvariant(),
                archiveResult.MigrationId.ToString("N"),
                EncodeBase64Url(Encoding.UTF8.GetBytes(pipeName)),
                token);
            string argument = ArgumentPrefix + value;
            if (argument.Length > 16384)
            {
                throw new InvalidOperationException("The migration activation argument is too long.");
            }
            return argument;
        }

        private static void ValidateArchive(ArchiveCreationResult archiveResult)
        {
            if (archiveResult == null)
            {
                throw new ArgumentNullException("archiveResult");
            }
            if (archiveResult.MigrationId == Guid.Empty ||
                string.IsNullOrWhiteSpace(archiveResult.MigrationArchivePath) ||
                !File.Exists(archiveResult.MigrationArchivePath) ||
                !string.Equals(
                    Path.GetExtension(archiveResult.MigrationArchivePath),
                    ".zip",
                    StringComparison.OrdinalIgnoreCase) ||
                (File.GetAttributes(archiveResult.MigrationArchivePath) &
                    FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException("The migration archive is missing or unsafe.");
            }
            if (!IsLowerHexSha256(archiveResult.MigrationArchiveSha256) ||
                !CdpiInstallerService.VerifySha256(
                    archiveResult.MigrationArchivePath,
                    archiveResult.MigrationArchiveSha256))
            {
                throw new InvalidDataException("The migration archive SHA-256 is invalid.");
            }
        }

        private static bool IsLowerHexSha256(string value)
        {
            return value != null && value.Length == 64 && value.All(character =>
                character >= '0' && character <= '9' ||
                character >= 'a' && character <= 'f');
        }

        private static string CreateRandomBase64Url(int byteCount)
        {
            byte[] bytes = new byte[byteCount];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create())
            {
                random.GetBytes(bytes);
            }
            return EncodeBase64Url(bytes);
        }

        private static string EncodeBase64Url(byte[] bytes)
        {
            return Convert.ToBase64String(bytes)
                .TrimEnd('=')
                .Replace('+', '-')
                .Replace('/', '_');
        }

        private static bool FixedTimeEquals(string left, string right)
        {
            if (left == null || right == null || left.Length != right.Length)
            {
                return false;
            }
            int difference = 0;
            for (int index = 0; index < left.Length; index++)
            {
                difference |= left[index] ^ right[index];
            }
            return difference == 0;
        }

        private void ThrowIfDisposed()
        {
            if (disposed)
            {
                throw new ObjectDisposedException(nameof(MigrationHandoffSession));
            }
        }

        public void Dispose()
        {
            lock (syncRoot)
            {
                if (disposed)
                {
                    return;
                }
                disposed = true;
                externalCancellationRegistration.Dispose();
                lifetimeCancellation.Cancel();
                lifetimeCancellation.Dispose();
            }
        }
    }
}
