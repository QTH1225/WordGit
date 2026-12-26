# Preserve the upstream static executable byte for byte.
%global debug_package %{nil}
%global __os_install_post %{nil}
%global _build_id_links none
Name: wordgit
Version: %{upstream_version}
Release: %{upstream_release}%{?dist}
Summary: Local document version control for Word and WPS Writer
License: GPL-3.0-only
URL: https://github.com/QTH1225/WordGit
ExclusiveArch: x86_64
Requires: git >= 2.46
AutoReqProv: no

%description
WordGit CLI and optional WPS Writer add-in for local document version history.

%install
mkdir -p "%{buildroot}"
cp -R "$WORDGIT_STAGE/usr" "%{buildroot}/"

%files
/usr/bin/wordgit
/usr/share/wordgit
%license /usr/share/licenses/wordgit
%doc /usr/share/doc/wordgit
