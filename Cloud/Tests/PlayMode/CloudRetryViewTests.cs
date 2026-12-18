﻿using System.Collections;
using System.Linq;
using System.Threading;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
namespace RiseOn.Data.Cloud.Tests {
    public sealed class CloudRetryViewTests {
        [UnityTest] public IEnumerator ClosedViewCanBePresentedAgainAndAcceptChoice() => Retry(false);
        [UnityTest] public IEnumerator FailedViewCanBeRepairedAndPresentedAgain() => Retry(true);
        private IEnumerator Retry(bool failed) {
            var settings = ScriptableObject.CreateInstance<DataCloudSettings>();
            var panel = ScriptableObject.CreateInstance<PanelSettings>();
            var template = new GameObject("Cloud retry template", typeof(UIDocument), typeof(CloudDecisionTestView));
            template.GetComponent<UIDocument>().panelSettings = panel;
            var invalid = new GameObject("Invalid retry template");
            var conflict = new DataCloudConflict("Save set", new DataCloudCopy(null, null, true), new[] { new DataCloudCopy(null, null, true) });
            using var cancellation = new CancellationTokenSource();
            try {
                settings.conflictViewPrefab = failed ? invalid : template;
                var first = ConflictPresenter.ChooseAsync(settings, null, conflict, cancellation.Token); yield return null;
                if (failed) { Assert.That(first.IsFaulted, Is.True); Assert.That(first.Exception.GetBaseException(), Is.TypeOf<System.InvalidOperationException>()); }
                else {
                    var view = Object.FindObjectsByType<CloudDecisionTestView>().Single(v => v.gameObject != template);
                    Object.Destroy(view.gameObject); yield return null;
                    Assert.That(first.IsCompleted, Is.True); Assert.That(first.Result.Selection, Is.EqualTo(DataCloudSelection.Defer));
                }
                yield return null;
                Assert.That(Object.FindObjectsByType<CloudDecisionTestView>().Count(v => v.gameObject != template), Is.Zero);
                settings.conflictViewPrefab = template;
                var retry = ConflictPresenter.ChooseAsync(settings, null, conflict, cancellation.Token); yield return null;
                var reopened = Object.FindObjectsByType<CloudDecisionTestView>().Single(v => v.gameObject != template);
                var button = reopened.Document.rootVisualElement.Q<Button>(); button.Focus(); yield return null;
                using (var submit = NavigationSubmitEvent.GetPooled()) button.SendEvent(submit);
                for (var i = 0; i < 10 && !retry.IsCompleted; ++i) yield return null;
                Assert.That(retry.IsCompleted, Is.True); Assert.That(retry.Result.Selection, Is.EqualTo(DataCloudSelection.KeepLocal));
                yield return null;
                Assert.That(Object.FindObjectsByType<CloudDecisionTestView>().Count(v => v.gameObject != template), Is.Zero);
            } finally {
                cancellation.Cancel(); Object.Destroy(template); Object.Destroy(invalid); Object.Destroy(panel); Object.Destroy(settings);
            }
            yield return null;
        }
    }
}