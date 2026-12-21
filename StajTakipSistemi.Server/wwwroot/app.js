const { createApp, ref, computed, onMounted, watch } = Vue;

createApp({
  setup() {
    // State
    const currentUser = ref(null);
    // Eski kalıcı token varsa temizle; oturum yalnızca bu sekme açıkken saklansın (sessionStorage)
    localStorage.removeItem('token');
    const token = ref(sessionStorage.getItem('token') || '');
    const loading = ref(false);
    const loginError = ref('');
    const showLoginPassword = ref(false);
    const showRegisterPassword = ref(false);
    const authTab = ref('login'); // 'login' veya 'register'
    const registerSuccess = ref('');
    const registerError = ref('');

    const loginForm = ref({
      username: 'ogrenci',
      password: 'Ogrenci123!'
    });

    // Hoca Soru-Cevap 4. Madde: Kullanıcılar hesaplarını kendileri oluşturabilmelidir
    const registerForm = ref({
      username: '',
      password: '',
      email: '',
      fullName: '',
      studentNumber: '',
      tcNo: '',
      nationality: 'TC',
      department: 'Yazılım Mühendisliği',
      phoneNumber: '',
      address: ''
    });

    // Öğrenci Dokümanları
    const documents = ref([]);
    const showUploadModal = ref(false);
    const selectedReportDoc = ref(null);
    const parsedReport = ref({ results: [] });
    const popupAlert = ref(null);
    const fileValidationError = ref('');
    const googleFormUrlInput = ref('https://docs.google.com/forms/d/e/1FAIpQLSfltGHSbSoZ_g6VAloKOn1KRkEAIrmnp38eOdKO1Cl6EncPdw/viewform');

    // Dinamik Varsayılan Staj Tarihleri (Bugün + 40 gün → 30 gün kuralına her zaman uyumlu)
    const toIsoDate = (dt) => {
      const y = dt.getFullYear();
      const m = String(dt.getMonth() + 1).padStart(2, '0');
      const d = String(dt.getDate()).padStart(2, '0');
      return `${y}-${m}-${d}`;
    };
    const defaultStartObj = new Date();
    defaultStartObj.setDate(defaultStartObj.getDate() + 40);
    const defaultEndObj = new Date(defaultStartObj);
    defaultEndObj.setDate(defaultEndObj.getDate() + 28);
    const defaultStartYear = defaultStartObj.getFullYear();
    const defaultAcYear = defaultStartObj.getMonth() >= 8
      ? `${defaultStartYear}-${defaultStartYear + 1} Güz`
      : `${defaultStartYear - 1}-${defaultStartYear} Bahar`;

    // Evrak Yükleme / Düzenleme Form Verisi (Doküman Kural ve Kısıtlarına Göre Varsayılanlar)
    const editingDocId = ref(null);
    const uploadForm = ref({
      studentFullName: 'Göktuğ Büyüksarı',
      studentTcNo: '10000000146',
      nationality: 'TC',
      studentNumber: '250229061',
      department: 'Yazılım Mühendisliği',
      phoneNumber: '+90 535 100 44 40',
      email: 'ogrenci@ogr.kocaeli.edu.tr',
      address: 'Atatürk Mah. Cumhuriyet Cad. No: 12 Daire: 4 İzmit / Kocaeli',
      faxNumber: '',
      academicYear: defaultAcYear,
      submissionDate: toIsoDate(new Date()),
      startDate: toIsoDate(defaultStartObj),
      endDate: toIsoDate(defaultEndObj),
      declaredDaysCount: 20,
      companyName: 'Aselsan A.Ş.',
      companyAddress: 'ODTÜ Teknokent Ankara',
      engineerCount: 5,
      engineerGraduationDepartment: 'Yazılım Mühendisliği',
      hasStudentSignature: false,
      hasAdvisorSignature: false,
      hasEmployerSignatureAndStamp: true,
      googleFormUrl: ''
    });

    const selectedFile = ref(null);
    const selectedDaysArray = ref(['Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma']);

    // Final Etabı State: Anlık OCR Taraması, Rapor OCR/Google Form Detayı ve Ek-17 Önizleme
    const ocrScanning = ref(false);
    const liveOcrPreview = ref(null);
    const parsedOcr = ref(null);
    const parsedGoogleForm = ref(null);
    const ek17PreviewDoc = ref(null);

    // Admin State
    const adminTab = ref('documents');
    const adminDocuments = ref([]);
    const completedDocuments = ref([]);
    const datasetRecords = ref([]);
    const adminUsers = ref([]);
    const newAdminForm = ref({
      username: '',
      password: '',
      fullName: '',
      email: '',
      departmentTitle: 'Staj Komisyonu Üyesi',
      isSuperAdmin: false
    });
    const adminLogs = ref({ failedLogins: [], systemLogs: [], lockedUsers: [] });
    const adminSearch = ref('');
    const adminStatusFilter = ref('');
    const adminDepartmentFilter = ref('');
    const adminAcademicYearFilter = ref('');
    const adminDateFrom = ref('');
    const adminDateTo = ref('');
    const adminGoogleFormFilter = ref('');
    const adminSortBy = ref('newest');
    const datasetSearch = ref('');
    const adminReportSummary = ref({
      totalDocuments: 0,
      completedCount: 0,
      faultyCount: 0,
      inReviewCount: 0,
      approvalRate: 0,
      googleFormSyncedCount: 0,
      ek17GeneratedCount: 0,
      ocrAnalyzedCount: 0,
      averageOcrConfidence: 0,
      byDepartment: [],
      byAcademicYear: [],
      topCompanies: [],
      topViolations: [],
      filterOptions: { departments: [], academicYears: [] }
    });

    // Tarih 30 Gün Kuralı Hesaplayıcı
    const submissionDaysDiff = computed(() => {
      if (!uploadForm.value.startDate || !uploadForm.value.submissionDate) return 0;
      const start = new Date(uploadForm.value.startDate);
      const sub = new Date(uploadForm.value.submissionDate);
      const diffTime = start - sub;
      return Math.round(diffTime / (1000 * 60 * 60 * 24));
    });

    const suggestedSubDate = computed(() => {
      if (!uploadForm.value.startDate) return '';
      const start = new Date(uploadForm.value.startDate);
      start.setDate(start.getDate() - 30);
      return start.toLocaleDateString('tr-TR');
    });

    // Türkiye Resmi Tatilleri ve İş Günü Hesaplayıcı (Doküman Bölüm 6.3)
    const isOfficialHoliday = (d) => {
      const month = d.getMonth() + 1;
      const day = d.getDate();
      const year = d.getFullYear();
      const dateStr = year + '-' + String(month).padStart(2, '0') + '-' + String(day).padStart(2, '0');

      // Sabit Tarihli Resmi Tatiller (Ay-Gün)
      const fixed = ['1-1', '4-23', '5-1', '5-19', '7-15', '8-30', '10-29'];
      if (fixed.includes(month + '-' + day)) return true;

      // 2025 - 2026 Dini Bayram & Arife Günleri
      const variableHolidays = [
        // 2025 Ramazan & Kurban
        '2025-03-29', '2025-03-30', '2025-03-31', '2025-04-01',
        '2025-06-05', '2025-06-06', '2025-06-07', '2025-06-08', '2025-06-09',
        // 2026 Ramazan & Kurban
        '2026-03-19', '2026-03-20', '2026-03-21', '2026-03-22',
        '2026-05-26', '2026-05-27', '2026-05-28', '2026-05-29', '2026-05-30',
        // 2027 Ramazan & Kurban
        '2027-03-08', '2027-03-09', '2027-03-10', '2027-03-11',
        '2027-05-15', '2027-05-16', '2027-05-17', '2027-05-18', '2027-05-19'
      ];
      return variableHolidays.includes(dateStr);
    };

    const calculateDateHelper = () => {
      if (!uploadForm.value.startDate || !uploadForm.value.endDate) return;
      const start = new Date(uploadForm.value.startDate + 'T00:00:00');
      const end = new Date(uploadForm.value.endDate + 'T00:00:00');
      if (end < start) {
        uploadForm.value.declaredDaysCount = 0;
        return;
      }

      const dayNames = ['Pazar', 'Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma', 'Cumartesi'];
      const allowedDays = selectedDaysArray.value.length > 0
        ? selectedDaysArray.value
        : ['Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma'];

      let workingDays = 0;
      const cur = new Date(start);
      while (cur <= end) {
        const dayName = dayNames[cur.getDay()];
        if (allowedDays.includes(dayName) && !isOfficialHoliday(cur)) {
          workingDays++;
        }
        cur.setDate(cur.getDate() + 1);
      }

      uploadForm.value.declaredDaysCount = workingDays;
    };

    // Tarih veya seçilen günler değiştiğinde otomatik güncelle
    watch([
      () => uploadForm.value.startDate,
      () => uploadForm.value.endDate,
      () => selectedDaysArray.value
    ], () => {
      calculateDateHelper();
    }, { deep: true });

    // Helper: API İsteği Gönderme
    const apiFetch = async (url, options = {}) => {
      const headers = options.headers || {};
      if (token.value) {
        headers['Authorization'] = `Bearer ${token.value}`;
      }
      options.headers = headers;

      try {
        const response = await fetch(url, options);

        // 403 Forbidden: Yetkilendirme Katmanı (Doküman 4.2: Yetkisiz istekler 403 döner ve login sayfasına yönlendirilir)
        if (response.status === 403) {
          popupAlert.value = {
            isError: true,
            title: '403 YETKİSİZ ERİŞİM',
            message: 'Bu sayfaya veya işleme erişim yetkiniz bulunmamaktadır! Güvenlik kuralları gereği oturum sonlandırılıyor.'
          };
          logout(true);
          throw new Error('403 Yetkisiz Erişim');
        }

        if (response.status === 401) {
          logout(true);
          throw new Error('Oturum süresi doldu.');
        }

        return response;
      } catch (err) {
        console.error('API Error:', err);
        throw err;
      }
    };

    // Oturum Açma
    const login = async () => {
      loading.value = true;
      loginError.value = '';

      try {
        const res = await fetch('/api/auth/login', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(loginForm.value)
        });

        const data = await res.json();
        if (!res.ok) {
          loginError.value = data.message || 'Giriş yapılamadı.';
          return;
        }

        token.value = data.token;
        sessionStorage.setItem('token', data.token);
        currentUser.value = {
          id: data.userId,
          username: data.username,
          fullName: data.fullName,
          role: data.role
        };

        await loadUserProfile();

        if (currentUser.value.role === 'ROLE_ADMIN') {
          await loadAdminData();
        } else {
          await loadStudentDocuments();
        }
      } catch (err) {
        loginError.value = 'Sunucu bağlantı hatası oluştu.';
      } finally {
        loading.value = false;
      }
    };

    // Hoca Soru-Cevap 4. Madde: Kullanıcı Kayıt Olma Fonksiyonu
    const register = async () => {
      loading.value = true;
      registerError.value = '';
      registerSuccess.value = '';

      try {
        const res = await fetch('/api/auth/register', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(registerForm.value)
        });

        const data = await res.json();
        if (!res.ok) {
          registerError.value = data.message || 'Kayıt oluşturulamadı.';
          return;
        }

        registerSuccess.value = data.message || 'Kayıt başarılı! Şimdi giriş yapabilirsiniz.';
        // Formu temizle ve giriş sekmesine yönlendir
        loginForm.value.username = registerForm.value.username;
        loginForm.value.password = registerForm.value.password;
        setTimeout(() => {
          authTab.value = 'login';
        }, 1500);
      } catch (err) {
        registerError.value = 'Kayıt sırasında sunucu hatası oluştu.';
      } finally {
        loading.value = false;
      }
    };

    // Profil Yükleme
    const loadUserProfile = async () => {
      try {
        const res = await apiFetch('/api/auth/me');
        if (res.ok) {
          const profile = await res.json();
          currentUser.value = { ...currentUser.value, ...profile };
          // Form alanlarını öğrencinin kendi profiliyle ön doldur
          if (profile.role === 'ROLE_STUDENT') {
            uploadForm.value.studentFullName = profile.fullName;
            uploadForm.value.studentTcNo = profile.tcNo || '';
            uploadForm.value.studentNumber = profile.studentNumber || '';
            uploadForm.value.nationality = profile.nationality || 'TC';
            uploadForm.value.department = profile.department || 'Yazılım Mühendisliği';
            uploadForm.value.phoneNumber = profile.phoneNumber || '+90 532 111 22 33';
            uploadForm.value.email = profile.email || '';
            uploadForm.value.address = profile.residentialAddress || 'Atatürk Mah. Cumhuriyet Cad. No: 12 Daire: 4 İzmit / Kocaeli';
          }
        }
      } catch (err) { }
    };

    // Çıkış Yap (401/403 durumunda skipApi=true ile gereksiz tekrar isteği engellenir)
    const logout = async (skipApi = false) => {
      try {
        if (!skipApi && token.value) {
          await fetch('/api/auth/logout', {
            method: 'POST',
            headers: { 'Authorization': `Bearer ${token.value}` }
          });
        }
      } catch (e) { }

      token.value = '';
      currentUser.value = null;
      sessionStorage.removeItem('token');
      localStorage.removeItem('token');
      documents.value = [];
      adminDocuments.value = [];
      adminUsers.value = [];
    };

    const fillLogin = (u, p) => {
      loginForm.value.username = u;
      loginForm.value.password = p;
    };

    // Öğrenci Belgelerini Yükle
    const loadStudentDocuments = async () => {
      try {
        const res = await apiFetch('/api/documents/my-documents');
        if (res.ok) {
          documents.value = await res.json();
        }
      } catch (e) { }
    };

    // Dosya Seçimi ve Format Kontrolü (Doküman Bölüm 4.4)
    const onFileSelected = (e) => {
      const file = e.target.files[0];
      fileValidationError.value = '';
      if (!file) {
        selectedFile.value = null;
        return;
      }

      const allowed = ['.pdf', '.doc', '.docx', '.jpg', '.jpeg', '.png', '.webp'];
      const ext = '.' + file.name.split('.').pop().toLowerCase();

      if (!allowed.includes(ext)) {
        fileValidationError.value = `HATA: Seçilen dosya formatı (${ext}) geçersizdir! Yalnızca Word (.doc, .docx), PDF, JPEG, PNG ve WebP kabul edilmektedir.`;
        popupAlert.value = {
          isError: true,
          title: 'GEÇERSİZ DOSYA FORMATI!',
          message: `Kabul edilmeyen dosya formatı: ${ext}\nDoküman Kuralı (Bölüm 4.4): Yalnızca Word (.doc/.docx), PDF, JPEG, PNG, WebP kabul edilir. Diğer formatlar reddedilir.`
        };
        e.target.value = '';
        selectedFile.value = null;
        return;
      }

      selectedFile.value = file;
      liveOcrPreview.value = null;
    };

    // Final Etabı (Doküman 4.5): Yüklenen dosyada anlık OCR/HTR taraması yap ve formu otomatik doldur
    const runLiveOcrScan = async () => {
      if (!selectedFile.value) return;
      ocrScanning.value = true;
      liveOcrPreview.value = null;
      try {
        const formData = new FormData();
        formData.append('file', selectedFile.value);
        const res = await apiFetch('/api/documents/ocr-analyze', {
          method: 'POST',
          body: formData
        });
        const data = await res.json();
        if (!res.ok || !data.success) {
          popupAlert.value = {
            isError: true,
            title: 'OCR Tarama Hatası',
            message: data.message || 'Belge OCR ile analiz edilemedi.'
          };
          return;
        }

        const ocr = data.ocrResult;
        liveOcrPreview.value = ocr;

        // OCR ile okunan alanları forma otomatik yansıt
        const f = ocr.extractedFields || {};
        let filledCount = 0;
        if (f.studentFullName) { uploadForm.value.studentFullName = f.studentFullName; filledCount++; }
        if (f.studentTcNo) { uploadForm.value.studentTcNo = f.studentTcNo; filledCount++; }
        if (f.studentNumber) { uploadForm.value.studentNumber = f.studentNumber; filledCount++; }
        if (f.department) { uploadForm.value.department = f.department; filledCount++; }
        if (f.phoneNumber) { uploadForm.value.phoneNumber = f.phoneNumber; filledCount++; }
        if (f.email) { uploadForm.value.email = f.email; filledCount++; }
        if (f.address) { uploadForm.value.address = f.address; filledCount++; }
        if (f.companyName) { uploadForm.value.companyName = f.companyName; filledCount++; }
        if (f.companyAddress) { uploadForm.value.companyAddress = f.companyAddress; filledCount++; }
        if (f.academicYear) { uploadForm.value.academicYear = f.academicYear; filledCount++; }
        if (f.startDate) { uploadForm.value.startDate = f.startDate; filledCount++; }
        if (f.endDate) { uploadForm.value.endDate = f.endDate; filledCount++; }
        if (f.declaredDaysCount && !isNaN(parseInt(f.declaredDaysCount))) {
          uploadForm.value.declaredDaysCount = parseInt(f.declaredDaysCount);
          filledCount++;
        }
        if (f.engineerCount && !isNaN(parseInt(f.engineerCount))) {
          uploadForm.value.engineerCount = parseInt(f.engineerCount);
          filledCount++;
        }

        // Görsel veya metin bazlı imza/kaşe analizi yapıldıysa form onay kutucuklarını senkronize et
        if (ocr.signatureAnalysis) {
          if (ocr.signatureAnalysis.requiresReview) {
            uploadForm.value.hasEmployerSignatureAndStamp = false;
          } else if (ocr.signatureAnalysis.analyzedVisually) {
            uploadForm.value.hasStudentSignature = !!ocr.signatureAnalysis.studentSignatureDetected;
            uploadForm.value.hasAdvisorSignature = !!ocr.signatureAnalysis.advisorSignatureDetected;
            uploadForm.value.hasEmployerSignatureAndStamp = !!ocr.signatureAnalysis.employerStampOrSignatureDetected;
          } else if (ocr.signatureAnalysis.employerStampMissing || ocr.signatureAnalysis.employerSignatureMissing) {
            uploadForm.value.hasEmployerSignatureAndStamp = false;
          } else if (ocr.signatureAnalysis.employerStampOrSignatureDetected) {
            uploadForm.value.hasEmployerSignatureAndStamp = true;
          }
        }

        liveOcrPreview.value = { ...ocr, autoFilledCount: filledCount };
      } catch (e) {
        popupAlert.value = {
          isError: true,
          title: 'OCR Hatası',
          message: 'OCR analizi sırasında bir hata oluştu: ' + (e.message || e)
        };
      } finally {
        ocrScanning.value = false;
      }
    };

    // Yeni Evrak Yükleme Modalini Aç
    const openNewUploadModal = () => {
      editingDocId.value = null;
      selectedFile.value = null;
      liveOcrPreview.value = null;
      fileValidationError.value = '';
      calculateDateHelper();
      showUploadModal.value = true;
    };

    // Hatalı / Eksik Belgeyi Düzenleme (Revize Etme) Modalini Aç (Doküman Bölüm 5)
    const openEditDocumentModal = (doc) => {
      editingDocId.value = doc.id;
      selectedFile.value = null;
      liveOcrPreview.value = null;
      fileValidationError.value = '';
      uploadForm.value = {
        studentFullName: doc.studentFullName || '',
        studentTcNo: doc.studentTcNo || '',
        nationality: doc.nationality || 'TC',
        studentNumber: doc.studentNumber || '',
        department: doc.department || 'Yazılım Mühendisliği',
        phoneNumber: doc.phoneNumber || '',
        email: doc.email || '',
        address: doc.address || '',
        faxNumber: doc.faxNumber || '',
        academicYear: doc.academicYear || defaultAcYear,
        submissionDate: doc.submissionDate ? doc.submissionDate.substring(0, 10) : toIsoDate(new Date()),
        startDate: doc.startDate ? doc.startDate.substring(0, 10) : toIsoDate(defaultStartObj),
        endDate: doc.endDate ? doc.endDate.substring(0, 10) : toIsoDate(defaultEndObj),
        declaredDaysCount: doc.declaredDaysCount || 20,
        companyName: doc.companyName || '',
        companyAddress: doc.companyAddress || '',
        engineerCount: doc.engineerCount ?? 1,
        engineerGraduationDepartment: doc.engineerGraduationDepartment || '',
        hasStudentSignature: !!doc.hasStudentSignature,
        hasAdvisorSignature: !!doc.hasAdvisorSignature,
        hasEmployerSignatureAndStamp: !!doc.hasEmployerSignatureAndStamp,
        googleFormUrl: doc.googleFormUrl || googleFormUrlInput.value
      };
      selectedDaysArray.value = doc.selectedDaysOfWeek
        ? doc.selectedDaysOfWeek.split(',').map(x => x.trim()).filter(Boolean)
        : ['Pazartesi', 'Salı', 'Çarşamba', 'Perşembe', 'Cuma'];
      showUploadModal.value = true;
    };

    // Evrak Gönderme / Düzenleme ve Kural Motorunu Tetikleme
    const submitUpload = async () => {
      // Yeni yüklemede dosya seçmek zorunludur
      if (!editingDocId.value && !selectedFile.value) {
        fileValidationError.value = 'Lütfen önce geçerli bir Ek-16 belge dosyası (.pdf, .doc, .docx, .jpg, .png, .webp) seçiniz!';
        popupAlert.value = {
          isError: true,
          title: 'Belge Dosyası Seçilmedi',
          message: 'Dosya yüklemeden Ek-16 başvurusu gönderilemez. Lütfen PDF, Word veya görsel formatında belgenizi seçiniz.'
        };
        return;
      }

      loading.value = true;
      try {
        uploadForm.value.selectedDaysOfWeek = selectedDaysArray.value.join(',');
        uploadForm.value.googleFormUrl = googleFormUrlInput.value;

        const formData = new FormData();
        if (selectedFile.value) {
          formData.append('file', selectedFile.value);
        }
        formData.append('documentData', JSON.stringify(uploadForm.value));

        let res;
        if (editingDocId.value) {
          // Mevcut 'Hatalı / Eksik' belgeyi (varsa yeni dosyayla birlikte) güncelle ve yeniden doğrula
          res = await apiFetch(`/api/documents/${editingDocId.value}`, {
            method: 'PUT',
            body: formData
          });
        } else {
          // Yeni Ek-16 belgesi yükle (POST /api/documents/upload)
          res = await apiFetch('/api/documents/upload', {
            method: 'POST',
            body: formData
          });
        }

        const data = await res.json();
        if (!res.ok) {
          popupAlert.value = {
            isError: true,
            title: editingDocId.value ? 'Güncelleme Başarısız' : 'Yükleme Başarısız',
            message: data.message || 'Evrak işlenemedi.'
          };
          return;
        }

        showUploadModal.value = false;
        editingDocId.value = null;
        await loadStudentDocuments();

        // Raporu göster
        viewReport(data.document);
      } catch (e) {
        console.error('Evrak yükleme hatası:', e);
        popupAlert.value = {
          isError: true,
          title: 'Hata',
          message: 'Evrak yükleme sırasında bir hata oluştu: ' + (e.message || e)
        };
      } finally {
        loading.value = false;
      }
    };

    // Rapor Modalini Aç
    const viewReport = (doc) => {
      selectedReportDoc.value = doc;
      try {
        const raw = typeof doc.validationReportJson === 'string'
          ? JSON.parse(doc.validationReportJson || '{}')
          : (doc.validationReportJson || {});

        const rawList = raw.results || raw.Results || [];
        const normalizedResults = rawList.map(r => ({
          ruleName: r.ruleName || r.RuleName || 'Kural Kontrolü',
          category: r.category || r.Category || 'Genel',
          isValid: r.isValid !== undefined ? r.isValid : (r.IsValid !== undefined ? r.IsValid : false),
          severity: r.severity !== undefined ? r.severity : (r.Severity !== undefined ? r.Severity : (r.isValid || r.IsValid ? 0 : 2)),
          message: r.message || r.Message || '',
          suggestion: r.suggestion || r.Suggestion || '',
          fieldName: r.fieldName || r.FieldName || ''
        }));

        parsedReport.value = {
          isOverallValid: raw.isOverallValid !== undefined ? raw.isOverallValid : (raw.IsOverallValid ?? false),
          finalStatus: raw.finalStatus || raw.FinalStatus || doc.status,
          errorCount: raw.errorCount !== undefined ? raw.errorCount : (raw.ErrorCount ?? normalizedResults.filter(x => x.severity === 2).length),
          warningCount: raw.warningCount !== undefined ? raw.warningCount : (raw.WarningCount ?? normalizedResults.filter(x => x.severity === 1).length),
          passedCount: raw.passedCount !== undefined ? raw.passedCount : (raw.PassedCount ?? normalizedResults.filter(x => x.severity === 0).length),
          suggestedSubmissionDate: raw.suggestedSubmissionDate || raw.SuggestedSubmissionDate || '',
          results: normalizedResults
        };
      } catch (e) {
        console.error('Rapor ayrıştırma hatası:', e);
        parsedReport.value = { results: [], errorCount: 0, warningCount: 0, passedCount: 0, isOverallValid: false };
      }

      // Final: OCR ve Google Form analiz verilerini ayrıştır
      try {
        parsedOcr.value = doc.ocrResultJson
          ? (typeof doc.ocrResultJson === 'string' ? JSON.parse(doc.ocrResultJson) : doc.ocrResultJson)
          : null;
      } catch { parsedOcr.value = null; }

      try {
        parsedGoogleForm.value = doc.googleFormSubmissionLog
          ? (typeof doc.googleFormSubmissionLog === 'string' ? JSON.parse(doc.googleFormSubmissionLog) : doc.googleFormSubmissionLog)
          : null;
      } catch { parsedGoogleForm.value = null; }
    };

    // Öğrenci Belge Silme (Tamamlandı statüsünde ise backend korumalıdır)
    const deleteDocument = async (id) => {
      if (!confirm('Bu evrakı silmek istediğinize emin misiniz?')) return;
      try {
        const res = await apiFetch(`/api/documents/${id}`, { method: 'DELETE' });
        const data = await res.json();
        if (res.ok) {
          await loadStudentDocuments();
        } else {
          popupAlert.value = {
            isError: true,
            title: 'Silme Engellendi',
            message: data.message
          };
        }
      } catch (e) { }
    };

    // Google Form URL Doğrulama (Doküman Bölüm 4.6)
    const verifyGoogleFormUrl = async (url) => {
      try {
        const res = await apiFetch('/api/documents/check-google-form', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ url })
        });
        const data = await res.json();
        popupAlert.value = {
          isError: !data.isValid,
          title: data.title,
          message: data.message
        };
      } catch (e) { }
    };

    // Admin Verilerini Yükle
    const loadAdminData = async () => {
      await Promise.all([
        loadAdminDocuments(),
        loadCompletedDocuments(),
        loadDatasetRecords(),
        loadAdminLogs(),
        loadAdminUsers(),
        loadAdminReportsSummary()
      ]);
    };

    const loadAdminUsers = async () => {
      try {
        const res = await apiFetch('/api/admin/admins');
        if (res.ok) adminUsers.value = await res.json();
      } catch (e) { }
    };

    // Çoklu Admin Yönetimi: Yeni yönetici hesabı oluştur
    const createNewAdmin = async () => {
      loading.value = true;
      try {
        const res = await apiFetch('/api/admin/admins', {
          method: 'POST',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify(newAdminForm.value)
        });
        const data = await res.json();
        popupAlert.value = {
          isError: !res.ok || !data.success,
          title: res.ok ? 'Yönetici Hesabı Oluşturuldu' : 'Yönetici Oluşturulamadı',
          message: data.message || 'İşlem tamamlandı.'
        };
        if (res.ok) {
          newAdminForm.value = {
            username: '',
            password: '',
            fullName: '',
            email: '',
            departmentTitle: 'Staj Komisyonu Üyesi',
            isSuperAdmin: false
          };
          await loadAdminUsers();
          await loadAdminLogs();
        }
      } catch (e) {
        popupAlert.value = { isError: true, title: 'Hata', message: 'Yönetici oluşturulurken hata oluştu.' };
      } finally {
        loading.value = false;
      }
    };

    // Çoklu Admin Yönetimi: Başka bir yönetici hesabını sil
    const deleteAdminAccount = async (admin) => {
      if (!confirm(`'${admin.username}' (${admin.fullName}) yönetici hesabını silmek istediğinize emin misiniz?`)) return;
      try {
        const res = await apiFetch(`/api/admin/admins/${admin.id}`, { method: 'DELETE' });
        const data = await res.json();
        popupAlert.value = {
          isError: !res.ok,
          title: res.ok ? 'Yönetici Silindi' : 'Silme Engellendi',
          message: data.message || ''
        };
        if (res.ok) {
          await loadAdminUsers();
          await loadAdminLogs();
        }
      } catch (e) { }
    };

    // Örnek CSV Dosyasını JWT Yetkisiyle İndir (401 hatasını önler)
    const downloadSampleCsv = async () => {
      await downloadAuthenticatedFile('/api/admin/dataset/sample', 'test_ogrenci_veriseti.csv');
    };

    const buildAdminFilterParams = () => {
      const params = new URLSearchParams();
      if (adminStatusFilter.value) params.set('status', adminStatusFilter.value);
      if (adminSearch.value) params.set('search', adminSearch.value);
      if (adminDepartmentFilter.value) params.set('department', adminDepartmentFilter.value);
      if (adminAcademicYearFilter.value) params.set('academicYear', adminAcademicYearFilter.value);
      if (adminDateFrom.value) params.set('startDateFrom', adminDateFrom.value);
      if (adminDateTo.value) params.set('startDateTo', adminDateTo.value);
      if (adminGoogleFormFilter.value) params.set('googleFormSynced', adminGoogleFormFilter.value);
      if (adminSortBy.value) params.set('sortBy', adminSortBy.value);
      return params.toString();
    };

    const loadAdminDocuments = async () => {
      try {
        const qs = buildAdminFilterParams();
        const url = qs ? `/api/admin/documents?${qs}` : '/api/admin/documents';
        const res = await apiFetch(url);
        if (res.ok) adminDocuments.value = await res.json();
      } catch (e) { }
    };

    const filterAdminDocs = () => {
      loadAdminDocuments();
    };

    const resetAdminFilters = () => {
      adminSearch.value = '';
      adminStatusFilter.value = '';
      adminDepartmentFilter.value = '';
      adminAcademicYearFilter.value = '';
      adminDateFrom.value = '';
      adminDateTo.value = '';
      adminGoogleFormFilter.value = '';
      adminSortBy.value = 'newest';
      loadAdminDocuments();
    };

    const loadAdminReportsSummary = async () => {
      try {
        const res = await apiFetch('/api/admin/reports/summary');
        if (res.ok) adminReportSummary.value = await res.json();
      } catch (e) { }
    };

    const loadCompletedDocuments = async () => {
      try {
        const res = await apiFetch('/api/admin/documents/completed');
        if (res.ok) completedDocuments.value = await res.json();
      } catch (e) { }
    };

    const loadDatasetRecords = async () => {
      try {
        const res = await apiFetch('/api/admin/dataset');
        if (res.ok) datasetRecords.value = await res.json();
      } catch (e) { }
    };

    const loadAdminLogs = async () => {
      try {
        const res = await apiFetch('/api/admin/logs');
        if (res.ok) adminLogs.value = await res.json();
      } catch (e) { }
    };

    // Admin Statü Değiştirme
    const changeStatusAdmin = async (id, status) => {
      try {
        const res = await apiFetch(`/api/admin/documents/${id}/status`, {
          method: 'PUT',
          headers: { 'Content-Type': 'application/json' },
          body: JSON.stringify({ status })
        });
        if (res.ok) {
          const data = await res.json();
          await loadAdminData();
          if (data.googleFormSubmission) {
            popupAlert.value = {
              isError: false,
              title: 'Statü Güncellendi & Google Form Senkronize Edildi',
              message: `${data.message}\nGoogle Form (${data.googleFormSubmission.mode}): ${data.googleFormSubmission.message}`
            };
          }
        }
      } catch (e) { }
    };

    // Admin Belge Silme
    const deleteAdminDoc = async (id) => {
      if (!confirm('Yönetici yetkisiyle bu belgeyi kalıcı olarak silmek istiyor musunuz?')) return;
      try {
        const res = await apiFetch(`/api/admin/documents/${id}`, { method: 'DELETE' });
        if (res.ok) {
          await loadAdminData();
        }
      } catch (e) { }
    };

    // Admin Test Veri Seti CSV Yükleme
    const uploadDatasetFile = async (e) => {
      const file = e.target.files[0];
      if (!file) return;

      const formData = new FormData();
      formData.append('file', file);

      try {
        const res = await apiFetch('/api/admin/dataset/upload', {
          method: 'POST',
          body: formData
        });

        const data = await res.json();
        if (res.ok) {
          popupAlert.value = {
            isError: false,
            title: 'Veri Seti Yüklendi',
            message: `Başarıyla ${data.addedRecords} yeni öğrenci eklendi, ${data.updatedRecords} kayıt güncellendi.`
          };
          await loadDatasetRecords();
        } else {
          popupAlert.value = {
            isError: true,
            title: 'Veri Seti Hatası',
            message: data.message || (data.errors && data.errors.join('\n'))
          };
        }
      } catch (err) { }
    };

    // Kilitli Kullanıcı (Öğrenci veya Başka Bir Admin) Kilidini Aç
    const unlockUser = async (userId) => {
      try {
        const res = await apiFetch(`/api/admin/users/${userId}/unlock`, { method: 'POST' });
        const data = await res.json();
        if (res.ok) {
          popupAlert.value = {
            isError: false,
            title: 'Hesap Kilidi Açıldı',
            message: data.message || 'Kullanıcı hesabı kilidi başarıyla kaldırıldı.'
          };
          await Promise.all([loadAdminLogs(), loadAdminUsers()]);
        } else {
          popupAlert.value = {
            isError: true,
            title: 'Kilit Açılamadı',
            message: data.message || 'İşlem başarısız.'
          };
        }
      } catch (e) { }
    };

    // Yardımcı: JWT Yetkili Dosya İndirme (Ek-17 PDF/Word ve CSV Raporları)
    const downloadAuthenticatedFile = async (url, fallbackFilename) => {
      loading.value = true;
      try {
        const res = await apiFetch(url);
        if (!res.ok) {
          let errMsg = 'Dosya indirilemedi.';
          try { const d = await res.json(); errMsg = d.message || errMsg; } catch { }
          popupAlert.value = { isError: true, title: 'İndirme Hatası', message: errMsg };
          return false;
        }

        const blob = await res.blob();
        const disposition = res.headers.get('Content-Disposition') || '';
        const fnMatch = disposition.match(/filename[^;=\n]*=((['"]).*?\2|[^;\n]*)/);
        const filename = fnMatch && fnMatch[1] ? fnMatch[1].replace(/['"]/g, '') : fallbackFilename;

        const blobUrl = URL.createObjectURL(blob);
        const link = document.createElement('a');
        link.href = blobUrl;
        link.download = filename;
        document.body.appendChild(link);
        link.click();
        link.remove();
        setTimeout(() => URL.revokeObjectURL(blobUrl), 2000);
        return true;
      } catch (e) {
        console.error('Dosya indirme hatası:', e);
        popupAlert.value = {
          isError: true,
          title: 'Hata',
          message: e && e.message ? `Dosya indirme sırasında hata oluştu: ${e.message}` : 'Dosya indirme sırasında hata oluştu.'
        };
        return false;
      } finally {
        loading.value = false;
      }
    };

    // Final Etabı (Doküman 4.7): Tekil veya Toplu Ek-17 Belgesi İndirme (Word .docx / PDF)
    const downloadEk17 = async (doc, format) => {
      const ext = format === 'pdf' ? 'pdf' : 'docx';
      const ok = await downloadAuthenticatedFile(
        `/api/admin/documents/${doc.id}/ek17/${ext}`,
        `EK17_${doc.studentNumber || doc.id}.${ext}`
      );
      if (ok) {
        await loadAdminData();
      }
    };

    const downloadBulkEk17 = async (format) => {
      const ext = format === 'pdf' ? 'pdf' : 'docx';
      const ok = await downloadAuthenticatedFile(
        `/api/admin/documents/completed/ek17/${ext}`,
        `EK17_Toplu_Liste.${ext}`
      );
      if (ok) {
        await loadAdminData();
        popupAlert.value = {
          isError: false,
          title: 'Toplu Ek-17 Belgesi Oluşturuldu',
          message: `Tamamlanan tüm başvurular için resmi Ek-17 (${ext.toUpperCase()}) çizelgesi başarıyla üretildi ve indirildi.`
        };
      }
    };

    // Final Etabı: Resmi Ek-17 Önizleme & Yazdırma
    const openEk17Preview = (doc) => {
      ek17PreviewDoc.value = doc;
    };

    const printEk17Preview = () => {
      window.print();
    };

    // Final Etabı (Doküman 4.6): Admin Panelinden Google Form Manuel / Yeniden Senkronizasyon
    const syncGoogleFormAdmin = async (doc) => {
      loading.value = true;
      try {
        const res = await apiFetch(`/api/admin/documents/${doc.id}/sync-google-form`, { method: 'POST' });
        const data = await res.json();
        popupAlert.value = {
          isError: !res.ok || !data.success,
          title: data.success ? 'Google Form Senkronizasyonu Başarılı' : 'Google Form Hatası',
          message: data.message || 'Google Form işlemi tamamlandı.'
        };
        await loadAdminData();
      } catch (e) {
        popupAlert.value = { isError: true, title: 'Hata', message: 'Google Form senkronizasyonunda hata oluştu.' };
      } finally {
        loading.value = false;
      }
    };

    // Final Etabı (Madde 2): Filtreli Başvuru Raporunu CSV İndir
    const exportFilteredCsv = async () => {
      const qs = buildAdminFilterParams();
      const url = qs ? `/api/admin/reports/export-csv?${qs}` : '/api/admin/reports/export-csv';
      await downloadAuthenticatedFile(url, 'Staj_Basvurulari_Raporu.csv');
    };

    // Yardımcı: Belgenin validationReportJson alanından hızlı hata/uyarı/geçen sayısını döndür
    const getDocRuleCounts = (doc) => {
      try {
        const raw = typeof doc.validationReportJson === 'string'
          ? JSON.parse(doc.validationReportJson || '{}')
          : (doc.validationReportJson || {});
        return {
          errors: raw.errorCount ?? raw.ErrorCount ?? 0,
          warnings: raw.warningCount ?? raw.WarningCount ?? 0,
          passed: raw.passedCount ?? raw.PassedCount ?? 0
        };
      } catch {
        return { errors: 0, warnings: 0, passed: 0 };
      }
    };

    // Filtreler (Sunucu tarafı filtrelemeyi destekler; istemci listesini döndürür)
    const filteredAdminDocs = computed(() => adminDocuments.value);

    const filteredDataset = computed(() => {
      if (!datasetSearch.value) return datasetRecords.value;
      const s = datasetSearch.value.toLowerCase();
      return datasetRecords.value.filter(r =>
        (r.fullName && r.fullName.toLowerCase().includes(s)) ||
        (r.studentNumber && r.studentNumber.toLowerCase().includes(s)) ||
        (r.tcNo && r.tcNo.includes(s))
      );
    });

    // Görsel Yardımcılar
    const getStatusBadgeClass = (status) => {
      switch (status) {
        case 'Tamamlandı': return 'bg-purple-100 text-purple-800 border border-purple-200';
        case 'Onaylandı': return 'bg-emerald-100 text-emerald-800 border border-emerald-200';
        case 'Hatalı / Eksik': return 'bg-red-100 text-red-800 border border-red-200';
        case 'İnceleniyor': return 'bg-indigo-100 text-indigo-800 border border-indigo-200';
        default: return 'bg-blue-100 text-blue-800 border border-blue-200';
      }
    };

    const getFileIcon = (ext) => {
      if (!ext) return 'fa-regular fa-file';
      ext = ext.toLowerCase();
      if (ext.includes('pdf')) return 'fa-regular fa-file-pdf text-red-500';
      if (ext.includes('doc')) return 'fa-regular fa-file-word text-blue-500';
      if (ext.includes('webp') || ext.includes('png') || ext.includes('jpg')) return 'fa-regular fa-file-image text-emerald-500';
      return 'fa-regular fa-file';
    };

    const formatDate = (dateStr) => {
      if (!dateStr) return '';
      try {
        const d = new Date(dateStr);
        return d.toLocaleDateString('tr-TR');
      } catch (e) {
        return dateStr;
      }
    };

    // İlk Yükleme
    onMounted(async () => {
      calculateDateHelper();
      if (token.value) {
        await loadUserProfile();
        if (currentUser.value?.role === 'ROLE_ADMIN') {
          await loadAdminData();
        } else if (currentUser.value?.role === 'ROLE_STUDENT') {
          await loadStudentDocuments();
        }
      }
    });

    
    return {
      currentUser,
      loading,
      loginError,
      loginForm,
      showLoginPassword,
      showRegisterPassword,
      authTab,
      registerForm,
      registerSuccess,
      registerError,
      register,
      documents,
      showUploadModal,
      selectedReportDoc,
      parsedReport,
      popupAlert,
      fileValidationError,
      googleFormUrlInput,
      uploadForm,
      selectedDaysArray,
      submissionDaysDiff,
      suggestedSubDate,
      adminTab,
      adminDocuments,
      completedDocuments,
      datasetRecords,
      adminLogs,
      adminSearch,
      adminStatusFilter,
      adminDepartmentFilter,
      adminAcademicYearFilter,
      adminDateFrom,
      adminDateTo,
      adminGoogleFormFilter,
      adminSortBy,
      adminReportSummary,
      datasetSearch,
      filteredAdminDocs,
      filteredDataset,
      selectedFile,
      editingDocId,
      ocrScanning,
      liveOcrPreview,
      parsedOcr,
      parsedGoogleForm,
      ek17PreviewDoc,
      adminUsers,
      newAdminForm,
      login,
      logout,
      fillLogin,
      onFileSelected,
      runLiveOcrScan,
      openNewUploadModal,
      openEditDocumentModal,
      submitUpload,
      viewReport,
      deleteDocument,
      verifyGoogleFormUrl,
      loadAdminDocuments,
      loadAdminReportsSummary,
      loadAdminUsers,
      createNewAdmin,
      deleteAdminAccount,
      downloadSampleCsv,
      filterAdminDocs,
      resetAdminFilters,
      changeStatusAdmin,
      deleteAdminDoc,
      uploadDatasetFile,
      unlockUser,
      downloadEk17,
      downloadBulkEk17,
      openEk17Preview,
      printEk17Preview,
      syncGoogleFormAdmin,
      exportFilteredCsv,
      getDocRuleCounts,
      getStatusBadgeClass,
      getFileIcon,
      formatDate,
      calculateDateHelper
    };
  }
}).mount('#app');
