use margin_contract::SurfaceId;
use std::collections::HashMap;
#[derive(Copy, Clone, Debug, PartialEq, Eq, Default)]
pub enum SurfaceState {
    #[default]
    Absent,
    Creating,
    Hidden,
    Visible,
    Disposing,
}
#[derive(Default, Debug)]
struct Slot {
    state: SurfaceState,
    generation: u64,
    deadline: Option<u64>,
}
#[derive(Debug)]
pub struct SurfaceLifecycleFsm {
    slots: HashMap<SurfaceId, Slot>,
    card_ms: u64,
    studio_ms: u64,
}
impl Default for SurfaceLifecycleFsm {
    fn default() -> Self {
        Self::new(180_000, 60_000)
    }
}
impl SurfaceLifecycleFsm {
    pub fn new(card_ms: u64, studio_ms: u64) -> Self {
        Self {
            slots: HashMap::new(),
            card_ms,
            studio_ms,
        }
    }
    pub fn set_idle_timeouts(&mut self, card_ms: u64, studio_ms: u64) {
        self.card_ms = card_ms;
        self.studio_ms = studio_ms;
    }
    pub fn idle_delay_ms(&self, id: SurfaceId) -> u64 {
        if id == SurfaceId::Studio {
            self.studio_ms
        } else {
            self.card_ms
        }
    }
    pub fn state(&self, id: SurfaceId) -> SurfaceState {
        self.slots.get(&id).map(|s| s.state).unwrap_or_default()
    }
    pub fn generation(&self, id: SurfaceId) -> u64 {
        self.slots.get(&id).map_or(0, |s| s.generation)
    }
    fn set(&mut self, id: SurfaceId, state: SurfaceState, deadline: Option<u64>) -> u64 {
        let s = self.slots.entry(id).or_default();
        s.generation += 1;
        s.state = state;
        s.deadline = deadline;
        s.generation
    }
    pub fn begin_create(&mut self, id: SurfaceId) -> u64 {
        self.set(id, SurfaceState::Creating, None)
    }
    pub fn created(&mut self, id: SurfaceId, generation: u64) -> bool {
        self.transition(
            id,
            generation,
            SurfaceState::Creating,
            SurfaceState::Visible,
        )
    }
    pub fn show(&mut self, id: SurfaceId) -> u64 {
        self.set(id, SurfaceState::Visible, None)
    }
    pub fn hide(&mut self, id: SurfaceId, now_ms: u64) -> u64 {
        if matches!(
            self.state(id),
            SurfaceState::Absent | SurfaceState::Disposing
        ) {
            return self.generation(id);
        }
        let delay = if id == SurfaceId::Studio {
            self.studio_ms
        } else {
            self.card_ms
        };
        self.set(id, SurfaceState::Hidden, Some(now_ms.saturating_add(delay)))
    }
    pub fn due(&self, now_ms: u64) -> Vec<(SurfaceId, u64)> {
        [
            SurfaceId::ResultCard,
            SurfaceId::QuickTranslate,
            SurfaceId::Studio,
        ]
        .into_iter()
        .filter_map(|id| {
            let s = self.slots.get(&id)?;
            (s.deadline? <= now_ms).then_some((id, s.generation))
        })
        .collect()
    }
    fn transition(
        &mut self,
        id: SurfaceId,
        generation: u64,
        from: SurfaceState,
        to: SurfaceState,
    ) -> bool {
        if let Some(s) = self.slots.get_mut(&id) {
            if s.generation == generation && s.state == from {
                s.state = to;
                s.deadline = None;
                return true;
            }
        }
        false
    }
    pub fn dispose_if_generation(&mut self, id: SurfaceId, generation: u64) -> bool {
        self.transition(
            id,
            generation,
            SurfaceState::Hidden,
            SurfaceState::Disposing,
        )
    }
    pub fn disposed(&mut self, id: SurfaceId, generation: u64) -> bool {
        self.transition(
            id,
            generation,
            SurfaceState::Disposing,
            SurfaceState::Absent,
        )
    }
}
#[cfg(test)]
mod tests {
    use super::*;
    #[test]
    fn stale_deadline() {
        use SurfaceId::*;
        let mut f = SurfaceLifecycleFsm::default();
        for id in [Studio, QuickTranslate, ResultCard] {
            let g = f.begin_create(id);
            assert!(f.created(id, g));
            f.hide(id, 1);
        }
        assert!(f.due(60000).is_empty());
        let due = f.due(60001);
        assert_eq!(due.len(), 1);
        f.show(Studio);
        assert!(!f.dispose_if_generation(Studio, due[0].1));
        let due = f.due(180001);
        assert_eq!(due.len(), 2);
        for (id, g) in due {
            assert!(f.dispose_if_generation(id, g));
            assert!(f.disposed(id, g));
            assert_eq!(f.state(id), SurfaceState::Absent)
        }
    }
}
