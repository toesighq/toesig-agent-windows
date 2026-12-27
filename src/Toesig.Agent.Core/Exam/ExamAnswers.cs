using System.Text.Json;

namespace Toesig.Agent.Core.Exam;

/// <summary>
/// What a child answered for one exam: granted, refused, or unavailable where the computer had no such device to ask about.
/// </summary>
public sealed record ExamAnswer(Guid Exam, GrantState Camera, GrantState Microphone);

/// <summary>
/// The child's own answer, kept for the exam it was given in (W57-S1-AC4, D297), so an agent that starts again in the middle of an exam
/// asks nobody twice, a no stays a no, and a microphone never opens on a server's word. One small file in the agent's own folder: the
/// exam's id, the answer for each device and the time, with no name, no school and no computer in it. It is written whole or not at all,
/// through to the disk, since the power goes without warning where this runs. It goes with the exam's end or a release, a record more than a
/// day old is no record and is deleted, and the uninstall takes the folder. A file that does not read as one this wrote is no record. No
/// failure here stops an exam: without a record a child is asked, or nothing of the microphone is opened.
/// </summary>
/// <param name="folder">The agent's own data folder.</param>
/// <param name="time">The clock.</param>
/// <param name="log">The agent's log: a record that could not be written or removed, by the kind of failure.</param>
public sealed class ExamAnswers(string folder, TimeProvider time, Action<string>? log = null)
{
    /// <summary>The file's name in the agent's folder.</summary>
    public const string FileName = "exam-answer.json";

    /// <summary>How long a record counts.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(1);

    // Longer than any record this writes; a longer file is not one.
    private const int Longest = 512;

    private readonly Lock _gate = new();
    private readonly string _path = System.IO.Path.Combine(folder ?? throw new ArgumentNullException(nameof(folder)), FileName);

    // Where a record is written before it takes its name; one the power left there is removed as the agent starts.
    private string Unfinished => _path + ".new";

    /// <summary>What the child answered for <paramref name="exam"/> on this computer, or null when there is no record of it.</summary>
    public ExamAnswer? Read(Guid exam)
    {
        lock (_gate)
        {
            return Current() is { } answer && answer.Exam == exam ? answer : null;
        }
    }

    /// <summary>Keeps <paramref name="answer"/> in place of whatever was kept: one exam runs at a time.</summary>
    public void Keep(ExamAnswer answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        using var body = new MemoryStream();
        using (var writer = new Utf8JsonWriter(body))
        {
            writer.WriteStartObject();
            writer.WriteString("exam", answer.Exam.ToString("D"));
            writer.WriteString("camera", ExamGrant.Wire(answer.Camera));
            writer.WriteString("microphone", ExamGrant.Wire(answer.Microphone));
            writer.WriteNumber("at", time.GetUtcNow().ToUnixTimeMilliseconds());
            writer.WriteEndObject();
        }

        lock (_gate)
        {
            try
            {
                _ = Directory.CreateDirectory(folder);
                using (var file = new FileStream(Unfinished, FileMode.Create, FileAccess.Write, FileShare.None, 512, FileOptions.WriteThrough))
                {
                    file.Write(body.GetBuffer(), 0, (int)body.Length);
                    file.Flush(flushToDisk: true);
                }

                File.Move(Unfinished, _path, overwrite: true);
            }
            catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
            {
                log?.Invoke($"the exam's answer could not be kept on this computer ({problem.GetType().Name}): if Toesig starts again in this exam, the student is asked again or nothing of the microphone is opened");
                Delete(Unfinished);
            }
        }
    }

    /// <summary>Forgets the answer to <paramref name="exam"/>, or to any exam when null: the exam is over, or the student was released.</summary>
    public void Forget(Guid? exam = null)
    {
        lock (_gate)
        {
            if (exam is null || Current()?.Exam == exam)
            {
                Delete(_path);
            }
        }
    }

    /// <summary>Deletes a record that no longer counts or was never finished, as the agent starts, so none is kept because nobody asked for it.</summary>
    public void DropOld()
    {
        lock (_gate)
        {
            Delete(Unfinished);
            _ = Current();
        }
    }

    // The record on the disk, or null; one that is too old, from a time to come or does not read is deleted. Called holding the gate.
    private ExamAnswer? Current()
    {
        try
        {
            byte[] bytes;
            using (var file = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                bytes = new byte[Longest + 1];
                int read = file.ReadAtLeast(bytes, bytes.Length, throwOnEndOfStream: false);
                bytes = bytes[..read];
            }

            if (bytes.Length <= Longest && Parsed(bytes) is var (answer, at) && time.GetUtcNow() - at is var age && age <= Kept && age >= -TimeSpan.FromMinutes(5))
            {
                return answer;
            }
        }
        catch (Exception problem) when (problem is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the exam's answer kept on this computer could not be read ({problem.GetType().Name})");
            return null;
        }

        Delete(_path);
        return null;
    }

    private void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (DirectoryNotFoundException)
        {
        }
        catch (Exception problem) when (problem is IOException or UnauthorizedAccessException)
        {
            log?.Invoke($"the exam's answer kept on this computer could not be deleted ({problem.GetType().Name})");
        }
    }

    // Exactly what Keep writes, and nothing else: four properties, each of its own kind, and only the three states an answer has.
    private static (ExamAnswer Answer, DateTimeOffset At)? Parsed(byte[] bytes)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(bytes);
            JsonElement root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 4
                || !root.TryGetProperty("exam", out JsonElement exam) || exam.ValueKind != JsonValueKind.String || !Guid.TryParseExact(exam.GetString(), "D", out Guid id)
                || !root.TryGetProperty("camera", out JsonElement camera) || State(camera) is not { } sees
                || !root.TryGetProperty("microphone", out JsonElement microphone) || State(microphone) is not { } hears
                || !root.TryGetProperty("at", out JsonElement at) || at.ValueKind != JsonValueKind.Number || !at.TryGetInt64(out long milliseconds)
                || milliseconds < 0 || milliseconds > DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
            {
                return null;
            }

            return (new ExamAnswer(id, sees, hears), DateTimeOffset.FromUnixTimeMilliseconds(milliseconds));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static GrantState? State(JsonElement element) => element.ValueKind != JsonValueKind.String ? null : element.GetString() switch
    {
        "GRANTED" => GrantState.Granted,
        "REFUSED" => GrantState.Refused,
        "UNAVAILABLE" => GrantState.Unavailable,
        _ => null,
    };
}
