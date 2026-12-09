namespace Kkeujeok.Model;

/// <summary>
/// 테스트 단계 ↔ 할 일 연결.
/// 단계의 시작일이 되면 그 단계가 할 일로 올라오고(이름 · 단계, 마감 = 단계 종료일),
/// 할 일을 체크하면 단계가 완료되고, 일정에서 단계를 완료하면 할 일도 체크된다.
/// 끝낸 할 일은 완료 기록으로 남아 월간보고 재료가 된다.
/// </summary>
public static class ScheduleSync
{
    /// <summary>어느 쪽에서 바뀌었는지. 완료 상태는 바뀐 쪽을 기준으로 맞춘다.</summary>
    public enum Source { None, Todos, Schedule }

    /// <summary>할 일 목록이 바뀌었으면 true (화면 갱신 필요).</summary>
    public static bool Run(DashData data, Source source, DateTime today)
    {
        bool changed = false;
        var steps = data.Evaluations
            .Where(e => e.IsTest)
            .SelectMany(e => e.Steps.Select(s => (Item: e, Step: s)))
            .ToDictionary(x => x.Step.Id, x => x);

        // 1) 연결된 할 일: 완료 상태 맞추기, 이름·마감 따라가기, 단계가 지워졌으면 안 끝난 할 일은 지움
        foreach (var task in data.Todos.Where(t => t.StepId != null).ToList())
        {
            if (!steps.TryGetValue(task.StepId, out var link))
            {
                if (!task.Done) { data.Todos.Remove(task); changed = true; }
                continue;
            }

            var step = link.Step;
            bool stepDone = step.Status == StepStatus.Done;
            if (source == Source.Todos && task.Done != stepDone)
            {
                step.Status = task.Done ? StepStatus.Done : StepStatus.Auto;
            }
            else if (source == Source.Schedule && task.Done != stepDone)
            {
                task.Done = stepDone;
                task.DoneAt = stepDone ? DateTime.Now : null;
                changed = true;
            }

            if (!task.Done)
            {
                string text = TextFor(link.Item, step);
                if (task.Text != text || task.DueDate != step.End.Date)
                {
                    task.Text = text;
                    task.DueDate = step.End.Date;
                    changed = true;
                }
            }
        }

        // 2) 시작일이 된 단계는 할 일로 (한 번만: 사용자가 할 일을 지웠으면 다시 만들지 않는다)
        foreach (var (item, step) in steps.Values)
        {
            if (step.TodoCreated || step.Start.Date > today.Date) continue;
            if (step.Status is StepStatus.Done or StepStatus.Hold) continue;
            data.Todos.Add(new TaskItem
            {
                Text = TextFor(item, step),
                DueDate = step.End.Date,
                StepId = step.Id,
            });
            step.TodoCreated = true;
            changed = true;
        }
        return changed;
    }

    /// <summary>"신규 장비 도입 · 진행", 업체가 있으면 "[A사] 설치 이슈 · 원인 분석"</summary>
    public static string TextFor(EvalItem item, EvalStep step) =>
        (string.IsNullOrWhiteSpace(item.Customer) ? "" : $"[{item.Customer.Trim()}] ") + $"{item.Name} · {step.ShortName}";
}
