using DogSC.Core.Editor;
using DogSC.Core.Media;
using DogSC.Core.Project;
using Xunit;

namespace DogSC.Core.Tests;

public class ZoomTrackTests
{
    [Fact]
    public void 缩放片段内部缓动到目标倍率()
    {
        var clip = new ZoomClip(Guid.NewGuid(), 0, 3, 2);
        ZoomTrack track = ZoomTrack.Create([clip], 5);

        Assert.Equal(1, track.Evaluate(0).Scale, precision: 5);
        Assert.Equal(1.5, track.Evaluate(0.175).Scale, precision: 5);
        Assert.Equal(2, track.Evaluate(1.5).Scale, precision: 5);
        Assert.Equal(2, track.Evaluate(2.5).Scale, precision: 5);
        Assert.True(track.Evaluate(3).IsIdentity);
        Assert.True(track.Evaluate(4).IsIdentity);
    }

    [Fact]
    public void 缩放片段保留焦点()
    {
        var clip = new ZoomClip(Guid.NewGuid(), 1, 2, 2, 0.2, 0.8);
        ZoomTrack track = ZoomTrack.Create([clip], 5);

        ZoomState state = track.Evaluate(2);
        Assert.Equal(0.2, state.Focus.X, precision: 5);
        Assert.Equal(0.8, state.Focus.Y, precision: 5);
        Assert.Equal(clip.Id, track.ClipAt(2)?.Id);
        Assert.Null(track.ClipAt(4));
    }

    [Fact]
    public void 拒绝超出时间线的缩放片段()
    {
        var clip = new ZoomClip(Guid.NewGuid(), 4, 2, 2);
        ZoomTrackException error = Assert.Throws<ZoomTrackException>(
            () => ZoomTrack.Create([clip], 5));
        Assert.Equal(ZoomTrackErrorKind.OutsideTimeline, error.Kind);
    }

    [Fact]
    public void 重叠片段在交叠处平滑过渡()
    {
        var first = new ZoomClip(Guid.NewGuid(), 0, 3, 2, 0.2, 0.2);
        var second = new ZoomClip(Guid.NewGuid(), 2, 3, 3, 0.8, 0.8);
        ZoomTrack track = ZoomTrack.Create([first, second], 5);

        Assert.Equal(2, track.Clips.Count);
        ZoomState atStart = track.Evaluate(2.0);
        Assert.Equal(2.0, atStart.Scale, precision: 2);
        Assert.Equal(0.2, atStart.Focus.X, precision: 2);

        ZoomState after = track.Evaluate(2.5);
        Assert.Equal(3.0, after.Scale, precision: 2);
        Assert.Equal(0.8, after.Focus.X, precision: 2);
    }

    [Fact]
    public void 缓动函数区分线性与缓入缓出()
    {
        Assert.Equal(0.25, ZoomTrack.ApplyEasing(0.25, ZoomEasing.Linear), 5);
        Assert.Equal(0.0625, ZoomTrack.ApplyEasing(0.25, ZoomEasing.EaseIn), 5);
        Assert.Equal(0.4375, ZoomTrack.ApplyEasing(0.25, ZoomEasing.EaseOut), 5);
        Assert.True(
            ZoomTrack.ApplyEasing(0.25, ZoomEasing.Smooth)
            < ZoomTrack.ApplyEasing(0.25, ZoomEasing.Linear));
    }

    [Fact]
    public void 关键帧之间按缓动插值()
    {
        var clip = new ZoomClip(
            Guid.NewGuid(),
            0,
            4,
            2,
            0.5,
            0.5,
            ZoomEasing.Linear,
            [
                new ZoomKeyframe(0, 1, 0.2, 0.2),
                new ZoomKeyframe(2, 3, 0.8, 0.8),
                new ZoomKeyframe(4, 1, 0.2, 0.2),
            ]);
        ZoomTrack track = ZoomTrack.Create([clip], 5);

        Assert.Equal(1, track.Evaluate(0).Scale, precision: 5);
        ZoomState middle = track.Evaluate(1);
        Assert.Equal(2, middle.Scale, precision: 5);
        Assert.Equal(0.5, middle.Focus.X, precision: 5);
        Assert.Equal(2, track.Evaluate(3).Scale, precision: 5);
    }

    [Fact]
    public void 有关键帧时不额外施加片段缓动()
    {
        var clip = new ZoomClip(
            Guid.NewGuid(),
            0,
            3,
            2,
            0.5,
            0.5,
            ZoomEasing.Smooth,
            [
                new ZoomKeyframe(0, 2, 0.5, 0.5),
                new ZoomKeyframe(3, 2, 0.5, 0.5),
            ]);
        ZoomTrack track = ZoomTrack.Create([clip], 4);

        Assert.Equal(2, track.Evaluate(0.05).Scale, precision: 5);
        Assert.Equal(2, track.Evaluate(1.5).Scale, precision: 5);
    }

    [Fact]
    public void 关键帧超出片段时长被拒绝()
    {
        var clip = new ZoomClip(
            Guid.NewGuid(),
            0,
            2,
            2,
            0.5,
            0.5,
            ZoomEasing.Smooth,
            [new ZoomKeyframe(3, 2)]);
        ZoomTrackException error = Assert.Throws<ZoomTrackException>(
            () => ZoomTrack.Create([clip], 5));
        Assert.Equal(ZoomTrackErrorKind.InvalidClip, error.Kind);
    }

    [Fact]
    public void 拒绝无效参数()
    {
        var clip = new ZoomClip(Guid.NewGuid(), 0, 1, 2) with { Scale = 0.5 };
        ZoomTrackException error = Assert.Throws<ZoomTrackException>(
            () => ZoomTrack.Create([clip], 5));
        Assert.Equal(ZoomTrackErrorKind.InvalidClip, error.Kind);
    }
}

public class ZoomClipTransformTests
{
    [Fact]
    public void 拆分主轨后缩放保持原输出区间()
    {
        TimelineMap oldMap = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            4);
        Guid zoomId = Guid.NewGuid();
        var clip = new ZoomClip(zoomId, 1, 2, 2);

        SourceSequence split = TimelineEditing.Split(
            SourceSequence.CreateFullRecording(),
            2,
            Guid.NewGuid(),
            4);
        TimelineMap newMap = TimelineMap.Create(split, 4);

        IReadOnlyList<ZoomClip> result = ZoomClipTransforms.Remap(
            [clip],
            oldMap,
            newMap);

        ZoomClip remapped = Assert.Single(result);
        Assert.Equal(zoomId, remapped.Id);
        Assert.Equal(1, remapped.StartTime, precision: 5);
        Assert.Equal(2, remapped.Duration, precision: 5);
    }

    [Fact]
    public void 删除开头后缩放随源时钟前移()
    {
        TimelineMap oldMap = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            4);
        var clip = new ZoomClip(Guid.NewGuid(), 1, 1, 2);

        SourceSequence trimmed = TimelineEditing.TrimLeft(
            SourceSequence.CreateFullRecording(),
            TimelineMap.FullRecordingSegmentId,
            1,
            4);
        TimelineMap newMap = TimelineMap.Create(trimmed, 4);

        IReadOnlyList<ZoomClip> result = ZoomClipTransforms.Remap(
            [clip],
            oldMap,
            newMap);

        ZoomClip remapped = Assert.Single(result);
        Assert.Equal(0, remapped.StartTime, precision: 5);
        Assert.Equal(1, remapped.Duration, precision: 5);
    }

    [Fact]
    public void 删除中间片段后缩放只保留未删除部分()
    {
        SourceSequence oldSequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        TimelineMap oldMap = TimelineMap.Create(oldSequence, 6);
        var clip = new ZoomClip(Guid.NewGuid(), 0.5, 3, 2);

        SourceSequence newSequence = TimelineMapTests.Sequence((4, 2));
        TimelineMap newMap = TimelineMap.Create(newSequence, 6);

        IReadOnlyList<ZoomClip> result = ZoomClipTransforms.Remap(
            [clip],
            oldMap,
            newMap);

        ZoomClip remapped = Assert.Single(result);
        Assert.Equal(0, remapped.StartTime, precision: 5);
        Assert.Equal(1.5, remapped.Duration, precision: 5);
    }

    [Fact]
    public void 变速后缩放按输出时钟压缩()
    {
        TimelineMap oldMap = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            4);
        var clip = new ZoomClip(Guid.NewGuid(), 2, 2, 2);

        SourceSequence changed = TimelineMapTests.Sequence((0, 2, 1), (2, 2, 2));
        TimelineMap newMap = TimelineMap.Create(changed, 4);

        IReadOnlyList<ZoomClip> result = ZoomClipTransforms.Remap(
            [clip],
            oldMap,
            newMap);

        ZoomClip remapped = Assert.Single(result);
        Assert.Equal(2, remapped.StartTime, precision: 5);
        Assert.Equal(1, remapped.Duration, precision: 5);
    }

    [Fact]
    public void 变速后关键帧随源时钟压缩()
    {
        TimelineMap oldMap = TimelineMap.Create(
            SourceSequence.CreateFullRecording(),
            4);
        var clip = new ZoomClip(
            Guid.NewGuid(),
            2,
            2,
            2,
            0.5,
            0.5,
            ZoomEasing.Linear,
            [
                new ZoomKeyframe(0, 1, 0.2, 0.2),
                new ZoomKeyframe(1, 3, 0.8, 0.8),
            ]);

        SourceSequence changed = TimelineMapTests.Sequence((0, 2, 1), (2, 2, 2));
        TimelineMap newMap = TimelineMap.Create(changed, 4);

        ZoomClip remapped = Assert.Single(
            ZoomClipTransforms.Remap([clip], oldMap, newMap));

        Assert.Equal(2, remapped.StartTime, precision: 5);
        Assert.Equal(1, remapped.Duration, precision: 5);
        Assert.Equal(2, remapped.Keyframes?.Count);
        Assert.Equal(0, remapped.Keyframes![0].Time, precision: 5);
        Assert.Equal(0.5, remapped.Keyframes[1].Time, precision: 5);
    }

    [Fact]
    public void 删除区间内的关键帧被丢弃()
    {
        SourceSequence oldSequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        TimelineMap oldMap = TimelineMap.Create(oldSequence, 6);
        var clip = new ZoomClip(
            Guid.NewGuid(),
            0.5,
            3,
            2,
            0.5,
            0.5,
            ZoomEasing.Linear,
            [
                new ZoomKeyframe(0.5, 1, 0.2, 0.2),
                new ZoomKeyframe(1.4, 2, 0.5, 0.5),
                new ZoomKeyframe(2.5, 3, 0.8, 0.8),
            ]);

        TimelineMap newMap = TimelineMap.Create(
            TimelineMapTests.Sequence((4, 2)),
            6);

        ZoomClip remapped = Assert.Single(
            ZoomClipTransforms.Remap([clip], oldMap, newMap));

        Assert.Equal(1.5, remapped.Duration, precision: 5);
        ZoomKeyframe keyframe = Assert.Single(remapped.Keyframes!);
        Assert.Equal(1.0, keyframe.Time, precision: 5);
        Assert.Equal(3, keyframe.Scale, precision: 5);
    }

    [Fact]
    public void 删除全部缩放区间后片段消失()
    {
        SourceSequence oldSequence = TimelineMapTests.Sequence((0, 2), (4, 2));
        TimelineMap oldMap = TimelineMap.Create(oldSequence, 6);
        var clip = new ZoomClip(Guid.NewGuid(), 0.5, 1, 2);

        SourceSequence newSequence = TimelineMapTests.Sequence((4, 2));
        TimelineMap newMap = TimelineMap.Create(newSequence, 6);

        IReadOnlyList<ZoomClip> result = ZoomClipTransforms.Remap(
            [clip],
            oldMap,
            newMap);

        Assert.Empty(result);
    }
}

public class ZoomProjectTests
{
    [Fact]
    public void 工程JSON保存缩放片段()
    {
        Guid zoomId = Guid.NewGuid();
        EditorProject project = EditorProject.Create(
            "缩放测试",
            DateTimeOffset.Now,
            new CaptureConfiguration(),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 4)))
            .WithTimeline(
                SourceSequence.CreateFullRecording(),
                [
                    new ZoomClip(
                        zoomId,
                        1,
                        2,
                        2.5,
                        0.3,
                        0.7,
                        ZoomEasing.EaseIn,
                        [
                            new ZoomKeyframe(0, 1.5, 0.2, 0.2),
                            new ZoomKeyframe(1, 3, 0.8, 0.8),
                        ]),
                ]);

        EditorProject decoded = EditorProjectJson.Deserialize(
            EditorProjectJson.Serialize(project));

        ZoomClip clip = Assert.Single(decoded.Timeline.ZoomClips);
        Assert.Equal(zoomId, clip.Id);
        Assert.Equal(1, clip.StartTime, precision: 5);
        Assert.Equal(2, clip.Duration, precision: 5);
        Assert.Equal(2.5, clip.Scale, precision: 5);
        Assert.Equal(0.3, clip.FocusX, precision: 5);
        Assert.Equal(0.7, clip.FocusY, precision: 5);
        Assert.Equal(ZoomEasing.EaseIn, clip.Easing);
        Assert.Equal(2, clip.Keyframes?.Count);
        Assert.Equal(0, clip.Keyframes![0].Time, precision: 5);
        Assert.Equal(3, clip.Keyframes[1].Scale, precision: 5);
    }

    [Fact]
    public void 旧缩放片段缺少缓动与关键帧时使用默认值()
    {
        const string json = """
        {
          "version": 1,
          "title": "旧缩放",
          "createdAt": "2026-11-16T10:00:00+08:00",
          "capture": { "source": "整块屏幕" },
          "media": {
            "screen": {
              "relativePath": "media/screen-0001.mp4",
              "duration": 4
            }
          },
          "timeline": {
            "sourceSequence": { "kind": "fullRecording" },
            "zoomClips": [
              {
                "id": "8f5b7c2e-6d3a-4c1e-9b0f-2a7d6e5c4b3a",
                "startTime": 1,
                "duration": 2,
                "scale": 2
              }
            ]
          },
          "recordingMarkers": []
        }
        """;

        EditorProject project = EditorProjectJson.Deserialize(json);

        ZoomClip clip = Assert.Single(project.Timeline.ZoomClips);
        Assert.Equal(ZoomEasing.Smooth, clip.Easing);
        Assert.Null(clip.Keyframes);
    }

    [Fact]
    public void 旧工程没有缩放字段时使用空集合()
    {
        const string json = """
        {
          "version": 1,
          "title": "旧工程",
          "createdAt": "2026-11-16T10:00:00+08:00",
          "capture": { "source": "整块屏幕" },
          "media": {
            "screen": {
              "relativePath": "media/screen-0001.mp4",
              "duration": 4
            }
          },
          "timeline": { "sourceSequence": { "kind": "fullRecording" } },
          "recordingMarkers": []
        }
        """;

        EditorProject project = EditorProjectJson.Deserialize(json);

        Assert.Empty(project.Timeline.ZoomClips);
    }

    [Fact]
    public void 超出时间线的缩放工程拒绝打开()
    {
        EditorProject project = EditorProject.Create(
            "无效缩放",
            DateTimeOffset.Now,
            new CaptureConfiguration(),
            new EditorMediaManifest(
                new EditorMediaReference("media/screen-0001.mp4", duration: 4)))
            .WithTimeline(
                SourceSequence.CreateFullRecording(),
                [new ZoomClip(Guid.NewGuid(), 10, 1, 2)]);

        Assert.Throws<ZoomTrackException>(
            () => EditorProjectJson.Deserialize(
                EditorProjectJson.Serialize(project)));
    }

    [Fact]
    public void 编辑状态包含序列与缩放()
    {
        Guid zoomId = Guid.NewGuid();
        var first = new EditorState(
            SourceSequence.CreateFullRecording(),
            [new ZoomClip(zoomId, 1, 2, 2)]);
        var second = new EditorState(
            SourceSequence.CreateFullRecording(),
            [new ZoomClip(zoomId, 1, 2, 3)]);

        Assert.NotEqual(first, second);
        Assert.Equal(
            first,
            new EditorState(
                SourceSequence.CreateFullRecording(),
                [new ZoomClip(zoomId, 1, 2, 2)]));

        var history = new EditorHistory<EditorState>();
        history.Reset(first);
        Assert.False(history.Record(new EditorState(
            SourceSequence.CreateFullRecording(),
            [new ZoomClip(zoomId, 1, 2, 2)])));
    }
}
