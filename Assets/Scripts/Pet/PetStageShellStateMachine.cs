namespace DesktopAI
{
    public sealed class PetStageShellStateMachine
    {
        private bool pointerOverPet;

        public bool IsPinned { get; private set; }
        public bool IsPanelVisible { get; private set; }
        public bool IsRadialVisible { get; private set; }
        public bool IsDetailExpanded { get; private set; }

        public void SetPointerOverPet(bool isOverPet)
        {
            pointerOverPet = isOverPet;
            RefreshRadialVisibility();
        }

        public void TogglePanel()
        {
            if (IsPanelVisible)
            {
                IsPinned = false;
                IsPanelVisible = false;
                RefreshRadialVisibility();
                return;
            }

            IsPanelVisible = true;
            RefreshRadialVisibility();
        }

        public void SetPanelVisible(bool visible)
        {
            IsPanelVisible = IsPinned ? true : visible;
            RefreshRadialVisibility();
        }

        public void SetPinned(bool pinned)
        {
            IsPinned = pinned;
            if (IsPinned)
            {
                IsPanelVisible = true;
                RefreshRadialVisibility();
                return;
            }

            if (!pointerOverPet)
            {
                IsPanelVisible = false;
            }

            RefreshRadialVisibility();
        }

        public void TogglePinned()
        {
            SetPinned(!IsPinned);
        }

        public void ToggleDetailExpanded()
        {
            IsDetailExpanded = !IsDetailExpanded;
        }

        public void SetDetailExpanded(bool detailExpanded)
        {
            IsDetailExpanded = detailExpanded;
        }

        private void RefreshRadialVisibility()
        {
            IsRadialVisible = pointerOverPet || IsPanelVisible || IsPinned;
        }
    }
}
