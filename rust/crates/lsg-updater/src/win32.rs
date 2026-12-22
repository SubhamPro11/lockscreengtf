use std::path::Path;

#[cfg(windows)]
mod imp {
    use std::ffi::OsStr;
    use std::os::windows::ffi::OsStrExt;
    use std::path::Path;
    use std::ptr;

    const SYNCHRONIZE: u32 = 0x0010_0000;
    const WAIT_OBJECT_0: u32 = 0x0000_0000;
    const WAIT_TIMEOUT: u32 = 0x0000_0102;

    const WTD_UI_NONE: u32 = 2;
    const WTD_REVOKE_NONE: u32 = 0;
    const WTD_CHOICE_FILE: u32 = 1;
    const WTD_STATEACTION_VERIFY: u32 = 1;
    const WTD_STATEACTION_CLOSE: u32 = 2;
    const TRUST_E_NOSIGNATURE: i32 = -2146762496; // 0x800B0100

    #[repr(C)]
    struct Guid {
        data1: u32,
        data2: u16,
        data3: u16,
        data4: [u8; 8],
    }

    #[repr(C)]
    struct WintrustFileInfo {
        cb_struct: u32,
        pcwsz_file_path: *const u16,
        h_file: *mut core::ffi::c_void,
        pg_known_subject: *const Guid,
    }

    #[repr(C)]
    struct WintrustData {
        cb_struct: u32,
        p_policy_callback_data: *mut core::ffi::c_void,
        p_sip_client_data: *mut core::ffi::c_void,
        dw_ui_choice: u32,
        fdw_revocation_checks: u32,
        dw_union_choice: u32,
        p_file: *mut WintrustFileInfo,
        dw_state_action: u32,
        h_wvt_state_data: *mut core::ffi::c_void,
        pwsz_url_reference: *const u16,
        dw_prov_flags: u32,
        dw_ui_context: u32,
        p_signature_settings: *mut core::ffi::c_void,
    }

    const WINTRUST_ACTION_GENERIC_VERIFY_V2: Guid = Guid {
        data1: 0x00AAC56B,
        data2: 0xCD44,
        data3: 0x11d0,
        data4: [0x8C, 0xC2, 0x00, 0xC0, 0x4F, 0xC2, 0x95, 0xEE],
    };

    #[link(name = "kernel32")]
    unsafe extern "system" {
        fn OpenProcess(
            dw_desired_access: u32,
            b_inherit_handle: i32,
            dw_process_id: u32,
        ) -> *mut core::ffi::c_void;
        fn WaitForSingleObject(h_handle: *mut core::ffi::c_void, dw_milliseconds: u32) -> u32;
        fn CloseHandle(h_object: *mut core::ffi::c_void) -> i32;
    }

    #[link(name = "wintrust")]
    unsafe extern "system" {
        fn WinVerifyTrust(
            hwnd: *mut core::ffi::c_void,
            pg_action_id: *const Guid,
            p_wvt_data: *mut core::ffi::c_void,
        ) -> i32;
    }

    pub fn wait_for_process_exit(pid: u32, timeout_ms: u32) -> bool {
        if pid == 0 {
            return true;
        }
        // SAFETY: OpenProcess/WaitForSingleObject/CloseHandle are standard Win32 APIs; handle is checked and always closed.
        unsafe {
            let handle = OpenProcess(SYNCHRONIZE, 0, pid);
            if handle.is_null() {
                return true;
            }
            let wait = WaitForSingleObject(handle, timeout_ms);
            CloseHandle(handle);
            wait == WAIT_OBJECT_0 || wait != WAIT_TIMEOUT
        }
    }

    pub fn verify_authenticode_if_signed(path: &Path) -> Result<(), String> {
        let wide: Vec<u16> = OsStr::new(path).encode_wide().chain(Some(0)).collect();
        let mut file_info = WintrustFileInfo {
            cb_struct: std::mem::size_of::<WintrustFileInfo>() as u32,
            pcwsz_file_path: wide.as_ptr(),
            h_file: ptr::null_mut(),
            pg_known_subject: ptr::null(),
        };
        let mut data = WintrustData {
            cb_struct: std::mem::size_of::<WintrustData>() as u32,
            p_policy_callback_data: ptr::null_mut(),
            p_sip_client_data: ptr::null_mut(),
            dw_ui_choice: WTD_UI_NONE,
            fdw_revocation_checks: WTD_REVOKE_NONE,
            dw_union_choice: WTD_CHOICE_FILE,
            p_file: &mut file_info,
            dw_state_action: WTD_STATEACTION_VERIFY,
            h_wvt_state_data: ptr::null_mut(),
            pwsz_url_reference: ptr::null(),
            dw_prov_flags: 0,
            dw_ui_context: 0,
            p_signature_settings: ptr::null_mut(),
        };

        let action = WINTRUST_ACTION_GENERIC_VERIFY_V2;
        // SAFETY: WinVerifyTrust receives valid pointers to stack-allocated structs for the call duration.
        let status = unsafe {
            WinVerifyTrust(
                ptr::null_mut(),
                &action,
                (&mut data as *mut WintrustData).cast(),
            )
        };

        data.dw_state_action = WTD_STATEACTION_CLOSE;
        // SAFETY: Closing the verification state opened above.
        unsafe {
            WinVerifyTrust(
                ptr::null_mut(),
                &action,
                (&mut data as *mut WintrustData).cast(),
            );
        }

        if status == 0 || status == TRUST_E_NOSIGNATURE {
            Ok(())
        } else {
            Err(format!(
                "Authenticode verification failed (0x{:08X}).",
                status as u32
            ))
        }
    }
}

#[cfg(not(windows))]
mod imp {
    use std::path::Path;

    pub fn wait_for_process_exit(_pid: u32, _timeout_ms: u32) -> bool {
        true
    }

    pub fn verify_authenticode_if_signed(_path: &Path) -> Result<(), String> {
        Ok(())
    }
}

pub fn wait_for_process_exit(pid: u32, timeout_ms: u32) -> bool {
    imp::wait_for_process_exit(pid, timeout_ms)
}

pub fn verify_authenticode_if_signed(path: &Path) -> Result<(), String> {
    imp::verify_authenticode_if_signed(path)
}
