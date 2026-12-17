namespace OotModStudio.Preview.Render;

/// The poses the user saved, by name, in one text file in the pose files' layout (<see cref="JointPoses"/>).
/// <paramref name="file"/> null: kept only while the app runs.
public sealed class PoseLibrary(string? file)
{
    List<JointPoses.Saved>? _poses;

    public IReadOnlyList<JointPoses.Saved> All => _poses ??= file != null && File.Exists(file) ? JointPoses.Read(File.ReadAllText(file)) : [];

    /// Keeps the edits as <paramref name="name"/>; a pose of that name is replaced. False when there is nothing in them.
    public bool Save(string name, PreviewModel m, IReadOnlyDictionary<int, JointEdit> edits)
    {
        if (JointPoses.Read(JointPoses.Write(name, m, edits)) is not [var pose]) return false;
        Keep([.. All.Where(p => p.Name != pose.Name), pose]);
        return true;
    }

    public void Delete(string name) => Keep([.. All.Where(p => p.Name != name)]);

    void Keep(List<JointPoses.Saved> poses)
    {
        if (file != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", string.Concat(poses.Select(JointPoses.Write)));
            File.Move(file + ".tmp", file, true);
        }
        _poses = poses;
    }
}
