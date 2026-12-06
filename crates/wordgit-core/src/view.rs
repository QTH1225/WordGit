//! Everything the history pane shows, read with as few Git processes as possible.

use crate::history::{Repo, Revision, HEADS};
use crate::remote::{RemoteState, REMOTE_PREFIX};
use crate::{object_id, Error, Result};
use serde::Serialize;
use std::collections::BTreeMap;

#[derive(Clone, Debug, Serialize)]
pub struct RepositoryView {
    pub remote: RemoteState,
    /// Local branches, then remote-tracking references when a remote is linked.
    pub branches: Vec<String>,
    pub history: Vec<Revision>,
}

impl Repo {
    /// All branch tips and the relevant configuration in two Git processes, plus the history.
    pub fn read_view(&self) -> Result<RepositoryView> {
        if !self.exists() {
            let remote = RemoteState {
                local_branch: "main".into(),
                remote_branch: "main".into(),
                remote_reference: format!("{REMOTE_PREFIX}main"),
                ..Default::default()
            }
            .finish();
            return Ok(RepositoryView { remote, branches: Vec::new(), history: Vec::new() });
        }
        let mut tips = BTreeMap::new();
        let heads = self.heads();
        let tracking = self.tracking_prefix();
        let references = self.text(&["for-each-ref", "--sort=refname", "--format=%(refname)%00%(objectname)", &heads, &tracking])?;
        for line in references.split(['\r', '\n']).filter(|l| !l.is_empty()) {
            let fields: Vec<&str> = line.split('\0').collect();
            if fields.len() != 2 {
                return Err(Error::data(t!("history.badBranches")));
            }
            tips.insert(fields[0].to_string(), object_id(fields[1])?);
        }
        let local = self.active_branch()?;
        let upstream = self.local_ref(&local)?[HEADS.len()..].to_string();
        let mut settings = BTreeMap::new();
        let config = self.invoke(
            None,
            None,
            &["config", "--local", "--null", "--get-regexp", "^(remote\\.origin\\.url|branch\\..*\\.merge)$"],
        )?;
        if config.code != 1 {
            let bytes = config.checked()?.stdout;
            for entry in String::from_utf8_lossy(&bytes).split('\0').filter(|e| !e.is_empty()) {
                if let Some((key, value)) = entry.split_once('\n') {
                    settings.insert(key.to_string(), value.to_string());
                }
            }
        }
        let merge = settings.get(&format!("branch.{upstream}.merge"));
        let remote_branch = merge.and_then(|m| m.strip_prefix(&heads)).unwrap_or(&local).to_string();
        let mut state = RemoteState {
            url: settings.get("remote.origin.url").cloned(),
            local_tip: tips.get(&format!("{heads}{local}")).cloned(),
            remote_reference: format!("{REMOTE_PREFIX}{remote_branch}"),
            local_branch: local,
            remote_branch,
            ..Default::default()
        };
        if state.url.is_some() {
            state.remote_tip = tips.get(&self.storage_ref(&state.remote_reference)?).cloned();
        }
        let state = self.complete_sync_state(state)?;
        let mut branches: Vec<String> = tips.keys().filter_map(|r| r.strip_prefix(&heads)).map(str::to_string).collect();
        if state.linked {
            let head = format!("{tracking}HEAD");
            branches.extend(
                tips.keys()
                    .filter(|r| **r != head)
                    .filter_map(|r| r.strip_prefix(&tracking))
                    .map(|name| format!("{REMOTE_PREFIX}{name}")),
            );
        }
        Ok(RepositoryView { remote: state, branches, history: self.history(None)? })
    }
}
